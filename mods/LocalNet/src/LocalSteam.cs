// The stand-in for Steam: one lobby and one message connection between two processes over 127.0.0.1.
// The host owns the lobby data; every change goes to the other side in order over one TCP connection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using Steamworks;

namespace LocalNetTest
{
    internal static class LocalSteam
    {
        // Individual account IDs with account numbers at the very end of the range, so they belong to nobody.
        private const ulong AccountBase = 76561197960265728UL;
        internal static readonly CSteamID HostId = new CSteamID(AccountBase + 0xFFFFFF01UL), GuestId = new CSteamID(AccountBase + 0xFFFFFF02UL);
        internal static readonly CSteamID LobbyId = new CSteamID(109775240999999999UL);
        private const int MaxLobbyValue = 8192;

        internal static CSteamID Self => Settings.Host ? HostId : GuestId;
        internal static CSteamID Peer => Settings.Host ? GuestId : HostId;
        internal static bool IsFake(CSteamID id) => id == HostId || id == GuestId;
        internal static string NameOf(CSteamID id) => id == HostId ? "LocalHost" : "LocalGuest";

        // ---- lobby state, guarded by Gate (lock order: Gate, then WriteGate) ----
        private static readonly object Gate = new object();
        private static bool _exists, _public = true;
        private static int _limit = 8;
        private static CSteamID _owner;
        private static readonly List<CSteamID> Members = new List<CSteamID>();
        // Steam compares lobby keys without case, and the game relies on it ("mapFile" / "mapfile").
        private static readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<ulong, Dictionary<string, string>> MemberData = new Dictionary<ulong, Dictionary<string, string>>();
        private static readonly List<KeyValuePair<CSteamID, byte[]>> Chat = new List<KeyValuePair<CSteamID, byte[]>>();
        private static SteamAPICall_t _joinCall;

        // ---- messages, guarded by Inbox ----
        private sealed class Message { internal byte[] Bytes; internal DateTime Due; internal long Number; }
        private static readonly Dictionary<int, Queue<Message>> Inbox = new Dictionary<int, Queue<Message>>();
        private static readonly HashSet<IntPtr> Handed = new HashSet<IntPtr>();
        private static long _number;
        internal static long SentMessages, ReceivedMessages, SentBytes, ReceivedBytes;

        // ---- callbacks, delivered from SteamAPI.RunCallbacks on the Unity thread ----
        private static readonly Queue<Action> Pending = new Queue<Action>();
        private static ulong _nextCall = 0xF10CA10000000000UL;

        // ---- connection ----
        private enum Frame : byte { Data = 1, MemberData, Join, Enter, Leave, Chat, Message, Lobby }
        private static readonly object WriteGate = new object();
        private static BinaryWriter _writer;
        internal static bool Connected { get { lock (WriteGate) return _writer != null; } }

        internal static void Start() => new Thread(ConnectionLoop) { IsBackground = true, Name = "LocalNet" }.Start();

        private static void ConnectionLoop()
        {
            TcpListener listener = null;
            while (true)
            {
                try
                {
                    TcpClient client;
                    if (Settings.Host)
                    {
                        if (listener == null) { listener = new TcpListener(IPAddress.Loopback, Settings.Port); listener.Start(1); }
                        client = listener.AcceptTcpClient();
                    }
                    else
                    {
                        client = new TcpClient(AddressFamily.InterNetwork);
                        try { client.Connect(IPAddress.Loopback, Settings.Port); }
                        catch (SocketException) { client.Close(); Thread.Sleep(500); continue; }
                    }
                    using (client)
                    {
                        client.NoDelay = true;
                        var stream = client.GetStream();
                        lock (Gate)
                        {
                            lock (WriteGate) _writer = new BinaryWriter(stream, Encoding.UTF8);
                            if (Settings.Host && _exists) SendSnapshot();
                        }
                        Plugin.Log("CONNECTED");
                        using (var reader = new BinaryReader(new BufferedStream(stream, 65536), Encoding.UTF8))
                            while (true) Read(reader);
                    }
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
                {
                    Plugin.Log("DISCONNECTED " + e.GetType().Name);
                }
                catch (ThreadAbortException) { return; }   // the game is closing
                catch (Exception e) { Plugin.Error("connection", e); }
                lock (WriteGate) _writer = null;
                lock (Gate)
                {
                    if (_exists) RemoveMember(Peer);
                    if (!Settings.Host) _exists = false;
                }
                Thread.Sleep(500);
            }
        }

        private static bool Send(Frame type, Action<BinaryWriter> body)
        {
            lock (WriteGate)
            {
                if (_writer == null) return false;
                try { _writer.Write((byte)type); body(_writer); _writer.Flush(); return true; }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException) { return false; }
            }
        }

        private static void Read(BinaryReader r)
        {
            var type = (Frame)r.ReadByte();
            switch (type)
            {
                case Frame.Data: { string k = r.ReadString(), v = r.ReadString(); lock (Gate) Data[k] = v; break; }
                case Frame.MemberData: { string k = r.ReadString(), v = r.ReadString(); lock (Gate) Of(Peer)[k] = v; break; }
                case Frame.Lobby: ReadSnapshot(r); break;
                case Frame.Join:
                {
                    bool ok;
                    lock (Gate)
                    {
                        ok = _exists && Members.Count < _limit;
                        if (ok && !Members.Contains(Peer)) { Of(Peer).Clear(); Members.Add(Peer); }
                        SendSnapshot();
                        Send(Frame.Enter, w => w.Write(ok));
                    }
                    Plugin.Log("LOBBY_JOIN_REQUEST accepted=" + ok);
                    break;
                }
                case Frame.Enter:
                {
                    bool ok = r.ReadBoolean();
                    lock (Gate) Complete(_joinCall, new LobbyEnter_t { m_ulSteamIDLobby = LobbyId.m_SteamID, m_EChatRoomEnterResponse = ok ? 1u : 4u });
                    break;
                }
                case Frame.Leave: lock (Gate) RemoveMember(Peer); break;
                case Frame.Chat: AddChat(Peer, r.ReadBytes(r.ReadInt32())); break;
                case Frame.Message:
                {
                    int channel = r.ReadInt32(), size = r.ReadInt32();
                    byte[] bytes = r.ReadBytes(size);
                    if (bytes.Length != size) throw new EndOfStreamException("message cut off");
                    lock (Inbox)
                    {
                        if (!Inbox.TryGetValue(channel, out var queue)) Inbox[channel] = queue = new Queue<Message>();
                        queue.Enqueue(new Message { Bytes = bytes, Due = DateTime.UtcNow.AddMilliseconds(Settings.LatencyMs), Number = ++_number });
                        ReceivedMessages++; ReceivedBytes += size;
                    }
                    break;
                }
                default: throw new InvalidDataException("unknown frame " + type);
            }
        }

        private static void SendSnapshot() => Send(Frame.Lobby, w =>
        {
            w.Write(_exists); w.Write(_limit); w.Write(_public); w.Write(_owner.m_SteamID);
            w.Write(Members.Count); foreach (var m in Members) w.Write(m.m_SteamID);
            WriteTable(w, Data);
            WriteTable(w, Of(Self));
        });

        private static void ReadSnapshot(BinaryReader r)
        {
            lock (Gate)
            {
                _exists = r.ReadBoolean(); _limit = r.ReadInt32(); _public = r.ReadBoolean(); _owner = new CSteamID(r.ReadUInt64());
                Members.Clear();
                for (int n = r.ReadInt32(); n > 0; n--) Members.Add(new CSteamID(r.ReadUInt64()));
                ReadTable(r, Data);
                ReadTable(r, Of(Peer));
            }
        }

        private static void WriteTable(BinaryWriter w, Dictionary<string, string> table)
        {
            w.Write(table.Count);
            foreach (var d in table) { w.Write(d.Key); w.Write(d.Value); }
        }

        private static void ReadTable(BinaryReader r, Dictionary<string, string> table)
        {
            table.Clear();
            for (int n = r.ReadInt32(); n > 0; n--) { string k = r.ReadString(); table[k] = r.ReadString(); }
        }

        private static Dictionary<string, string> Of(CSteamID id)
        {
            if (!MemberData.TryGetValue(id.m_SteamID, out var d))
                MemberData[id.m_SteamID] = d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return d;
        }

        private static void RemoveMember(CSteamID id)
        {
            if (!Members.Remove(id)) return;
            if (_owner == id && Members.Count > 0) _owner = Members[0];   // Steam hands the lobby to a remaining member
            if (Members.Count == 0) _exists = false;
            Plugin.Log("LOBBY_LEFT " + NameOf(id) + " remaining=" + Members.Count);
        }

        // ---- lobby calls ----
        internal static SteamAPICall_t CreateLobby(ELobbyType type, int max)
        {
            var call = NewCall();
            if (!Settings.Host)
            {
                Plugin.Log("CREATE_LOBBY refused: only the host role creates lobbies");
                Complete(call, new LobbyCreated_t { m_eResult = EResult.k_EResultFail });
                return call;
            }
            lock (Gate)
            {
                _exists = true; _limit = max; _public = type == ELobbyType.k_ELobbyTypePublic; _owner = Self;
                Members.Clear(); Members.Add(Self); Data.Clear(); MemberData.Clear(); Chat.Clear();
                SendSnapshot();
            }
            Plugin.Log("LOBBY_CREATED max=" + max);
            Complete(call, new LobbyCreated_t { m_eResult = EResult.k_EResultOK, m_ulSteamIDLobby = LobbyId.m_SteamID });
            return call;
        }

        internal static SteamAPICall_t RequestLobbyList()
        {
            var call = NewCall();
            bool visible;
            lock (Gate) visible = _exists && _public && !Members.Contains(Self);
            Complete(call, new LobbyMatchList_t { m_nLobbiesMatching = visible ? 1u : 0u });
            return call;
        }

        internal static SteamAPICall_t JoinLobby(CSteamID lobby)
        {
            var call = NewCall();
            lock (Gate)
            {
                _joinCall = call;
                if (lobby != LobbyId || !Send(Frame.Join, w => { }))
                    Complete(call, new LobbyEnter_t { m_ulSteamIDLobby = lobby.m_SteamID, m_EChatRoomEnterResponse = 2 });
            }
            return call;
        }

        internal static void LeaveLobby()
        {
            lock (Gate)
            {
                if (!Members.Contains(Self)) return;
                Send(Frame.Leave, w => { });
                RemoveMember(Self);
            }
        }

        internal static int MemberCount() { lock (Gate) return Members.Count; }
        internal static CSteamID MemberAt(int i) { lock (Gate) return i >= 0 && i < Members.Count ? Members[i] : default; }
        internal static CSteamID Owner() { lock (Gate) return Members.Contains(Self) ? _owner : default; }
        internal static string GetData(string key) { lock (Gate) return key != null && Data.TryGetValue(key, out var v) ? v : ""; }
        internal static bool LobbyKnown() { lock (Gate) return _exists; }
        internal static void SetPublic(bool value) { lock (Gate) { _public = value; SendSnapshot(); } }
        internal static void SetLimit(int value) { lock (Gate) { if (_limit == value) return; _limit = value; SendSnapshot(); } }

        internal static bool SetData(string key, string value)
        {
            value = value ?? "";
            lock (Gate)
            {
                if (_owner != Self || !Members.Contains(Self)) return false;
                if (Encoding.UTF8.GetByteCount(value) > MaxLobbyValue) { Plugin.Log("LOBBY_DATA_TOO_LONG " + key); return false; }
                if (Data.TryGetValue(key, out var old) && old == value) return true;
                Data[key] = value;
                Send(Frame.Data, w => { w.Write(key); w.Write(value); });
                return true;
            }
        }

        internal static string GetMemberData(CSteamID user, string key)
        {
            lock (Gate) return key != null && Of(user).TryGetValue(key, out var v) ? v : "";
        }

        internal static void SetMemberData(string key, string value)
        {
            value = value ?? "";
            lock (Gate)
            {
                if (!Members.Contains(Self)) return;
                var own = Of(Self);
                if (own.TryGetValue(key, out var old) && old == value) return;
                own[key] = value;
                Send(Frame.MemberData, w => { w.Write(key); w.Write(value); });
            }
        }

        // ---- lobby chat: Steam delivers a line to everyone, its sender included ----
        internal static bool SendChat(byte[] body, int size)
        {
            var copy = new byte[size];
            Array.Copy(body, copy, size);
            Send(Frame.Chat, w => { w.Write(size); w.Write(copy); });
            AddChat(Self, copy);
            return true;
        }

        private static void AddChat(CSteamID from, byte[] text)
        {
            int index;
            lock (Gate) { index = Chat.Count; Chat.Add(new KeyValuePair<CSteamID, byte[]>(from, text)); }
            var message = new LobbyChatMsg_t
            {
                m_ulSteamIDLobby = LobbyId.m_SteamID, m_ulSteamIDUser = from.m_SteamID,
                m_eChatEntryType = (byte)EChatEntryType.k_EChatEntryTypeChatMsg, m_iChatID = (uint)index
            };
            lock (Pending) Pending.Enqueue(() => Dispatcher.Raise(LobbyChatMsg_t.k_iCallback, message));
        }

        internal static int ReadChat(int index, out CSteamID user, byte[] buffer, int size)
        {
            lock (Gate)
            {
                user = default;
                if (index < 0 || index >= Chat.Count) return 0;
                user = Chat[index].Key;
                int n = Math.Min(size, Chat[index].Value.Length);
                Array.Copy(Chat[index].Value, buffer, n);
                return n;
            }
        }

        // ---- messages ----
        internal static EResult SendMessage(CSteamID to, IntPtr data, uint size, int channel)
        {
            if (to != Peer) return EResult.k_EResultNoConnection;
            var bytes = new byte[size];
            if (size > 0) Marshal.Copy(data, bytes, 0, bytes.Length);
            if (!Send(Frame.Message, w => { w.Write(channel); w.Write(bytes.Length); w.Write(bytes); })) return EResult.k_EResultNoConnection;
            Interlocked.Increment(ref SentMessages); Interlocked.Add(ref SentBytes, size);
            return EResult.k_EResultOK;
        }

        private static readonly int HeaderSize = Marshal.SizeOf(typeof(SteamNetworkingMessage_t));

        internal static int Receive(int channel, IntPtr[] result, int max)
        {
            lock (Inbox)
            {
                if (!Inbox.TryGetValue(channel, out var queue)) return 0;
                int n = 0;
                var now = DateTime.UtcNow;
                while (n < max && queue.Count > 0 && queue.Peek().Due <= now)
                {
                    var m = queue.Dequeue();
                    IntPtr block = Marshal.AllocHGlobal(HeaderSize + m.Bytes.Length);
                    var header = new SteamNetworkingMessage_t
                    {
                        m_pData = block + HeaderSize, m_cbSize = m.Bytes.Length, m_nChannel = channel, m_nMessageNumber = m.Number
                    };
                    header.m_identityPeer.SetSteamID(Peer);
                    Marshal.StructureToPtr(header, block, false);
                    Marshal.Copy(m.Bytes, 0, block + HeaderSize, m.Bytes.Length);
                    Handed.Add(block);
                    result[n++] = block;
                }
                return n;
            }
        }

        // False: not one of ours, Steam has to release it.
        internal static bool Release(IntPtr message)
        {
            lock (Inbox) if (!Handed.Remove(message)) return false;
            Marshal.FreeHGlobal(message);
            return true;
        }

        internal static void CloseSession() { lock (Inbox) foreach (var q in Inbox.Values) q.Clear(); }

        // ---- callbacks ----
        private static SteamAPICall_t NewCall() { lock (Pending) return new SteamAPICall_t(++_nextCall); }

        private static void Complete<T>(SteamAPICall_t call, T result) where T : struct
        {
            lock (Pending) Pending.Enqueue(() => Dispatcher.Finish(call, result));
        }

        internal static void RunPending()
        {
            int count;
            lock (Pending) count = Pending.Count;   // whatever the callbacks add runs in the next frame, as with Steam
            for (; count > 0; count--)
            {
                Action next;
                lock (Pending) next = Pending.Dequeue();
                try { next(); } catch (Exception e) { Plugin.Error("callback", e); }
            }
        }
    }

    // Hands results to the listeners Steamworks.NET has registered itself, so callers need no change.
    internal static class Dispatcher
    {
        private static T Table<T>(string field) where T : class =>
            AccessTools.Field(typeof(CallbackDispatcher), field)?.GetValue(null) as T ?? throw new MissingFieldException("CallbackDispatcher." + field);
        private static MethodInfo Internal(Type type, string name) =>
            AccessTools.Method(type, name) ?? throw new MissingMethodException(type.Name + "." + name);

        private static Dictionary<ulong, List<CallResult>> _results;
        private static Dictionary<int, List<Callback>> _callbacks;
        private static object _sync;
        private static MethodInfo _runResult, _unregister, _runCallback;

        internal static void Bind()
        {
            _results = Table<Dictionary<ulong, List<CallResult>>>("m_registeredCallResults");
            _callbacks = Table<Dictionary<int, List<Callback>>>("m_registeredCallbacks");
            _sync = Table<object>("m_sync");
            _runResult = Internal(typeof(CallResult), "OnRunCallResult");
            _unregister = Internal(typeof(CallResult), "SetUnregistered");
            _runCallback = Internal(typeof(Callback), "OnRunCallback");
        }

        internal static void Finish<T>(SteamAPICall_t call, T result) where T : struct
        {
            List<CallResult> waiting;
            lock (_sync)
            {
                if (!_results.TryGetValue(call.m_SteamAPICall, out waiting)) return;
                _results.Remove(call.m_SteamAPICall);
            }
            WithMemory(result, memory =>
            {
                foreach (var w in waiting)
                {
                    _runResult.Invoke(w, new object[] { memory, false, call.m_SteamAPICall });
                    _unregister.Invoke(w, null);
                }
            });
        }

        internal static void Raise<T>(int id, T data) where T : struct
        {
            List<Callback> listeners;
            lock (_sync)
            {
                if (!_callbacks.TryGetValue(id, out var registered)) return;
                listeners = new List<Callback>(registered);
            }
            WithMemory(data, memory => { foreach (var l in listeners) _runCallback.Invoke(l, new object[] { memory }); });
        }

        private static void WithMemory<T>(T value, Action<IntPtr> use) where T : struct
        {
            IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(T)));
            try { Marshal.StructureToPtr(value, memory, false); use(memory); }
            finally { Marshal.FreeHGlobal(memory); }
        }
    }
}
