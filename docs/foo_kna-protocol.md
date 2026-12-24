# foo_kna ↔ KnA protocol (version 1)

`foo_kna` is KnA's companion component for the user's own foobar2000 (point 7 of docs/TODO.md). KnA never ships
foobar2000 itself; the component is KnA's code and may be shipped by KnA. KnA's side is
`src/KnA.Core/Music/Foobar2000Companion.cs`, tested against a fake component in
`tests/KnA.Core.Tests/Foobar2000CompanionTests.cs`.

## Transport

- A local named pipe, `\\.\pipe\kna-foobar2000-<user name>` (letters and digits kept, anything else `_`): pipes are
  machine-wide on Windows, so each user has their own. `KNA_FOOBAR2000_PIPE` overrides the name on KnA's side.
- On macOS (since 1.2) the same name is the Unix socket .NET opens for it: `$TMPDIR/CoreFxPipe_kna-foobar2000-<user name>`,
  readable by its user only.
- One request per connection. The component accepts several connections at once (one decode each).
- Every JSON message is one UTF-8 line ending with `\n`.

## Requests

### hello

```json
{"op":"hello","v":1}
```

Answer: `{"ok":true,"v":1,"component":"1.1.0","foobar2000":"foobar2000 v2.26.4","arch":"x64","dspPresets":["…"]}`.
`dspPresets` (since 1.1): the names of the user's DSP presets (Preferences → Playback → DSP Manager), read on
foobar2000's main thread through `dsp_config_manager_v2` (SDK: valid from the main thread only).

### decode

```json
{"op":"decode","v":1,"path":"D:\\Music\\a.ofr","subsong":0,"dsp":"playback"}
```

`dsp` (optional, since 1.1): `playback` runs the chain playback uses now (`get_core_settings`), any other value the
DSP preset with that name (unknown name = an error); since 1.4 `chain:<base64>` is a chain itself, as foobar2000's
converter presets store it (`dspChain`), refused when one of its DSPs is not installed. The chain runs through `dsp_manager`, flushed at the end
(`END_OF_TRACK | FLUSH`). The header then carries `"dsp":"<name>"` and describes the DSP's output format.

1. A header line. Success:

   ```json
   {"ok":true,"rate":44100,"channels":2,"mask":3,"bits":24,"float":false,"lossless":true,"length":215.4,
    "codec":"OptimFROG","meta":{"ARTIST":["A","B"],"TITLE":["…"]}}
   ```

   - `rate`, `channels`, `mask` (WAVE_FORMAT_EXTENSIBLE channel mask, foobar2000's own order) of the decoded audio.
   - `bits`: the source's bits per sample from its info (`bitspersample`), 0 when it has none (synthesised music).
   - `float`: the source itself is floating point. `lossless`: foobar2000's `encoding` info is not `lossy`.
   - `length` in seconds (0 when unknown), `codec` from the info, `meta`: every field with all its values.
   - Failure: `{"ok":false,"error":"…"}` and the pipe is closed.
2. The samples: blocks of `int32 length` (little-endian, bytes) + that many bytes of little-endian **float32**
   interleaved samples (a whole number of frames). A block of length 0 ends them.
3. A trailer line: `{"ok":true}`, or `{"ok":false,"error":"…"}` when decoding failed midway. KnA keeps nothing
   from a failed decode (no silent short file).

The format may not change within one decode (foobar2000 can change it between chunks): the component then ends
with `{"ok":false,"error":"format changed"}` (a later version may resample instead).

### tags / settags (since 1.2)

```json
{"op":"tags","v":1,"path":"D:\\Music\\a.tak","subsong":0}
{"op":"settags","v":1,"path":"D:\\Music\\a.tak","subsong":0,"meta":{"TITLE":["…"],"ARTIST":["A","B"],"COMMENT":[]}}
```

`settags` changes only the fields named in `meta` (an empty list removes one) through foobar2000's tag engine
(`input_info_writer`: `get_info`, `set_info`, `commit`). `meta` must be the last member: the component looks its other
members up by the first match. Both answer what the file has now, read again from it:
`{"ok":true,"length":215.4,"meta":{"title":["…"]}}` (names in any case), or `{"ok":false,"error":"…"}`. An older
component answers `unknown request`.

## "Send to KnA" (the context menu)

The component starts the program named in `kna.txt` (macOS: `foo_kna.txt` beside the bundle) with:
`--music=<destination>` (empty = KnA's own music settings), then each file; a file played as several tracks (a CUE
sheet, an image with one inside) is followed by `--tracks=1,3`, the selected ones. Since 1.3 the submenu "Send to KnA
for" lists the destinations and saved music presets of `kna-menu.txt` (macOS: `foo_kna-menu.txt`): one `id<TAB>name` line each, UTF-8, written
by KnA when it installs the component and at its start, read by the component when foobar2000 starts.

## KnA's side

- Tags (`FoobarTags`): TAK, TTA and OptimFROG always go through foobar2000 (TagLibSharp has no reader for them), every
  format when "Write tags through foobar2000" is on. KnA has foobar2000 write a copy next to the file, checks length
  and title, then swaps it in; undo goes through foobar2000 too. foobar2000's names: `ALBUM ARTIST`, `TOTALTRACKS`,
  `TOTALDISCS`, `MEDIA TYPE`; the MusicBrainz ones as in Vorbis comments.

- Files FFmpeg cannot read are decoded into a WAV in the job's work folder: integer PCM at the source's own depth
  when it has 16 or 24 bits (foobar2000's float samples hold those exactly), float32 otherwise; RF64 past 4 GB.
  Tags come from `meta` (TRACKNUMBER → track, DISCNUMBER → disc, ALBUM ARTIST → album_artist).
- When nothing answers, KnA finds foobar2000 (Settings → foobar2000) and, on Windows, starts it with `/hide` when
  foo_kna is installed, then waits up to 20 s for `hello`.
