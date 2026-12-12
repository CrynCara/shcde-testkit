# Mute

A small BepInEx 5 plugin that silences the game **inside the process** for test runs, for example when
several game instances run at the same time.

**Disabled by default.** `Enabled = false` means the plugin does nothing.

It mutes:

- the Unity audio listener (`AudioListener.volume = 0`): music, effects and speech,
- every `AudioSource` (`mute = true`), in case a source bypasses the listener,
- the sound of videos (intro, cutscenes, advisor clips), which play with "Direct" audio output and bypass the
  listener.

Only runtime values change: no game setting, no registry value, no file. The next start without this plugin (or
with `Enabled = false`) has sound again. Muting starts with the first rendered frame, so the intro video is
silent too.

The same code is in the shared helpers (`Testkit.Harness.AudioMute`, see [TestHelpers](../TestHelpers)); a test
plugin can mute through `ScenarioOptions.Mute` instead of installing this plugin. This plugin does not need the
harness DLL.

## Requirements

- Game build 2.8.0.2, BepInEx 5 (no Script Extender or APIShared API is used)

## Install

1. Build: `dotnet build -c Release` (output: `build/Mute/bin/Release/net481`).
2. Create `BepInEx/plugins/Mute` in the game folder, copy `Testkit.Mute.dll` and `info.json` there.
3. Start the game once; this writes `BepInEx/config/xcara.testkit.mute.cfg`. Set `Enabled = true`.

## Configuration

Section `[Mute]`:

| key | default | meaning |
|---|---|---|
| `Enabled` | `false` | silence the game in this process |

## Expected log lines

```
[Info   :Testkit Mute] TESTKIT mute: enabled; muting starts with the first Unity frame.
[Info   :Testkit Mute] TESTKIT mute: muted: AudioListener.volume = 0
[Info   :Testkit Mute] TESTKIT mute: muted: AudioSource.mute on 3 source(s)
[Info   :Testkit Mute] TESTKIT mute: muted: video audio, 1 track(s)
```

Each kind of action is logged once.
