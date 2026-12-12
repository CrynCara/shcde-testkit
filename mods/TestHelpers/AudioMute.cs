// Silences the game inside the process. Linked into mods/Mute as well, so that plugin needs no harness DLL.
//
// The game has two audio paths:
//   1. Music, effects and speech play through Unity AudioSources -> AudioListener.volume = 0, and every
//      AudioSource.mute = true in case a source bypasses the listener volume.
//   2. Videos (intro, cutscenes, advisor clips) play through Unity VideoPlayers whose audio output is "Direct",
//      which bypasses the AudioListener -> mute each audio track (or its target AudioSource).
// Only runtime fields are changed: no game setting, no registry value and no file. The next start without the
// caller has sound again.
//
// Call Tick() once per frame (Update, LateUpdate or an APIShared before-render registration). The listener is
// set every call; the scene search for sources and video players runs every SearchInterval calls because it is
// slower.
using System;
using UnityEngine;
using UnityEngine.Video;

namespace Testkit.Harness
{
    public static class AudioMute
    {
        public const int SearchInterval = 20;

        private static int _calls;
        private static bool _toldListener, _toldSources, _toldVideo;

        /// <summary>Optional log callback; each kind of action is reported once.</summary>
        public static Action<string> Log { get; set; }

        /// <summary>Mutes the listener now and, every <see cref="SearchInterval"/> calls, all sources and video tracks.</summary>
        public static void Tick()
        {
            MuteListener();
            if (_calls++ % SearchInterval != 0) return;
            MuteSources();
            MuteVideos();
        }

        public static void MuteListener()
        {
            try
            {
                if (AudioListener.volume != 0f) AudioListener.volume = 0f;
                Once(ref _toldListener, "muted: AudioListener.volume = 0");
            }
            catch (Exception e) { Once(ref _toldListener, "AudioListener mute failed: " + e.Message); }
        }

        public static int MuteSources()
        {
            int count = 0;
            try
            {
                foreach (AudioSource source in UnityEngine.Object.FindObjectsOfType<AudioSource>())
                    if (source != null && !source.mute) { source.mute = true; count++; }
                if (count > 0) Once(ref _toldSources, "muted: AudioSource.mute on " + count + " source(s)");
            }
            catch (Exception e) { Once(ref _toldSources, "AudioSource search failed: " + e.Message); }
            return count;
        }

        public static int MuteVideos()
        {
            int tracks = 0;
            try
            {
                foreach (VideoPlayer player in UnityEngine.Object.FindObjectsOfType<VideoPlayer>())
                {
                    if (player == null) continue;
                    for (ushort t = 0; t < player.audioTrackCount; t++)
                    {
                        if (player.audioOutputMode == VideoAudioOutputMode.Direct)
                        {
                            if (!player.GetDirectAudioMute(t)) { player.SetDirectAudioMute(t, true); tracks++; }
                        }
                        else if (player.audioOutputMode == VideoAudioOutputMode.AudioSource)
                        {
                            AudioSource target = player.GetTargetAudioSource(t);
                            if (target != null && !target.mute) { target.mute = true; tracks++; }
                        }
                    }
                }
                if (tracks > 0) Once(ref _toldVideo, "muted: video audio, " + tracks + " track(s)");
            }
            catch (Exception e) { Once(ref _toldVideo, "VideoPlayer search failed: " + e.Message); }
            return tracks;
        }

        private static void Once(ref bool told, string text)
        {
            if (told) return;
            told = true;
            try { Log?.Invoke(text); } catch (Exception) { }
        }
    }
}
