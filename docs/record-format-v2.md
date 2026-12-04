# PLUME record format v2

Design, 2026-12-03. Status: proposed, not scheduled. Mirrors the reviewed design document (https://claude.ai/artifact/V82dYRKwvovJNsHS3LYBwQ).

PLUME v2 turns `.plm` into an MCAP container of channels: one codec per engine (Unity first), beside LSL, input, markers, audio and video.

After an expert review, it is built mostly from proven parts: MCAP, Parquet, zstd, Zenoh, LSL clock correction and FFmpeg. Custom code is limited to scene state, seeking, checkpoints and Unity capture.

Measured on real records:

- files 2.5–4.5× smaller, without loss;
- seeks of about 10–30 ms instead of 1.2–2.5 s;
- Python reading a whole record in 0.2 s instead of 1–1.5 min.

## Architecture at a glance

```
Unity clients ──(C# capture → Rust core)──┐
Devices (LSL, audio, video) ──────────────┼──► MCAP container (.plm) ──► Readers (Unity viewer, Python, tools)
                                          │      channels + index          all decode through the same core,
Recording server (Zenoh) ─────────────────┘                                or MCAP + Parquet directly
```

- Each Unity client captures in C# and encodes in the Rust core.
- Devices add their own channels.
- Every reader decodes through the same core, or reads MCAP and Parquet directly.

## Decisions

Four choices are settled, four are proposed after the expert review, and seven are open, each with a recommendation.

| Topic | Status | Choice |
| --- | --- | --- |
| `.plm` structure | Decided | A container of channels; each engine stream is one codec channel. |
| Codecs | Decided | One codec per engine (`unity.v1` first, `unreal.v1` and `godot.v1` later), with no shared scene schema. |
| Clocks | Decided | One clock per channel. Offsets are measured with LSL's clock correction and stored with their uncertainty. Raw timestamps are never rewritten. |
| Multi-client | Decided | Clients stream to one recording server. Offline alternative: one file per client, merged with `mcap merge`. |
| Container framing | Proposed | MCAP, profile `plume` (all reviewers agree). |
| Chunk payload | Proposed | Standard Parquet buffers plus a small bit-delta pre-transform, instead of a custom column format: 1–9 % larger, and readable by any Parquet reader. |
| Codec core in Rust | Proposed | The libraries v2 relies on (mcap, parquet, zstd, Zenoh, FFmpeg, MediaCodec, meshopt) are first-class in Rust and have no Unity-compatible C# versions. Python no longer needs the core. To confirm with the Quest spike (Migration, phase 0). |
| Live streaming | Proposed | One Unity codec with two profiles, archive and live, over Zenoh (see Live streaming). |
| Unity versions | Open | Generic capture on Unity 6 only (`GenericBindingUtility`). Unity 2022.3, out of support since May 2025, keeps a typed path. |
| Lossy quantization | Open | Off by default, opt-in per field: positions rounded in double precision, rotations through glTF's 16-bit quaternion filter. |
| User script data | Open | Opt-in with `[PlumeRecord]`, for privacy and size. |
| Chunk duration | Open | 1 s for scene state. Signals are chunked by value count (≥ 4k values or 10–60 s). |
| Replay across Unity majors | Open | Not a goal unless you need it: it needs glTF asset export, not a format change. |
| Shared networked objects | Open | Record the network id, dedupe at read time. |
| Python dependencies | Open | numpy, pyarrow (or the lighter arro3) and Polars. pandas, DuckDB, Rerun and PyAV as optional extras. |

## Proven building blocks

Six expert reviews checked each part of the design against existing formats and libraries. v2 reuses them wherever they measure within a few percent of custom code. Only scene state, seeking, checkpoints, the bit-delta pre-transform and Unity capture stay custom.

| Need | Use | Evidence | Custom code left |
| --- | --- | --- | --- |
| Container, index, recovery, merge | MCAP (Rust `mcap`, Python `mcap`, C++); `mcap recover`, `merge`, `filter` | ROS 2's default format; MIT | Profile spec; an index channel with entity sets as Roaring bitmaps |
| Chunk payload | Parquet buffers (Rust `parquet`, pyarrow): byte-stream-split floats, delta-packed ids and times, dictionary strings | Stress 175.5 MB and hospital 112.0 MB, against 160.3 / 107.0 MB for the custom format; pyarrow reads a whole record in 0.19–0.23 s | Bit-delta and quantization pre-transforms (~100 lines) |
| Compression | zstd; LZ4 for the live profile | Frozen formats | None |
| Signals (ECG, EEG) | Parquet by default; pcodec as an optional encoding | Real 1 kHz ECG: 1.56 B/value, 0.85 with pcodec | None |
| Lossy rotations (opt-in) | glTF `EXT_meshopt_compression` 16-bit quaternion filter (meshoptimizer) | 13–16 % smaller than per-component 16-bit, max error 0.069° | None |
| Clock sync | liblsl `time_correction_ex`, already in the Quest build; drift fit ported from pyxdf | LabRecorder's method | ~150 lines of fitting |
| Transport, multi-client, live | Zenoh (reconnection, resend cache, late joiners, checkpoint queries); quinn as fallback | Used by ROS 2's `rmw_zenoh` | Glue in the core |
| Video and audio | FFmpeg (`ffmpeg-next`) on PC, MediaCodec (`ndk`) on Quest, Opus or FLAC; Foxglove's packet conventions; PyAV to read | Unity's `MediaEncoder` is editor-only | GPU readback and encoder setup |
| Unity numeric state (Unity 6) | `GenericBindingUtility`: lists, reads and writes animatable properties in one native call per batch | Present in the Unity 6 IL2CPP player; absent from 2022.3 | Readers for non-numeric members |
| Which members are state | Unity's own serialized layout, read by a dev-time tool | Transform's layout lists exactly its 4 real fields | Exceptions only |
| UI changes | UGUI and TMP change callbacks | Today 22 UI modules poll every frame | None |
| C# ↔ Rust | csbindgen, behind one table of function pointers | Used by Cysharp's native libraries on IL2CPP | ~100-line loader |
| Python analysis | Arrow tables into Polars (`join_asof`, `group_by`) | Trajectory 0.5–3 ms, heatmap 0.1–0.2 s | ~550 lines, from 3,810 |
| Exports | Parquet per type, Rerun via `send_columns`, MP4/MKV by remux | One-liners | XDF writer (no library writes XDF) |

**Rejected:**

- **Rerun as storage:** 951 / 446 MB measured, larger than today's files. No C# or Android support, and frequent breaking changes. Kept as an export.
- **Vortex, Lance, Arrow IPC:** 1.3–2.7× the custom size, or not append-friendly.
- **Per-column candidate search** (try raw, delta, XOR, dictionary per chunk): 0.06–1.2 % gain for 150–250 lines.
- **LabRecorder/XDF or Matroska as the container:** no per-channel index.
- **Netcode ghosts, `GameObjectRecorder`, AVPro, VideoKit:** ECS-only, editor-only, closed source or subscription.

## Expected gains

Every "v2" figure was measured by a prototype on real records (.NET 9 and Python, not yet in Unity or on Quest), except where marked (est.).

- **Stress:** 2,000 moving cubes, 70 s at 140 fps.
- **Hospital:** a real 211 s session, 21k transforms, 6.5k moving.

| Metric | Today | v2 |
| --- | --- | --- |
| Stress record size, lossless | 791 MB | 175.5 MB with Parquet payloads (4.5×); 160 MB with a custom format |
| Hospital record size, lossless | 284 MB | 112 MB (2.5×); 107 MB with a custom format |
| Bytes per transform update, lossless | 23–40 B | about 8–9.3 B |
| Bytes per transform update, opt-in lossy (0.1 mm, ≤ 0.069°) | 23–40 B | 2.6–3.1 B |
| ECG value at 1 kHz | 74 B raw, 12 B compressed | 1.56 B; 0.85 B with pcodec |
| Seek, viewer | 1.2–2.5 s | 7–8 ms in C#, p90 14 ms |
| Seek, Python | 1–13 s; up to 90 s without keyframes | 30 ms with 10 s checkpoints (159 ms with 60 s ones, so spacing follows a byte budget) |
| Open a record | 6.4 s full scan | milliseconds: MCAP summary |
| Full decode, Python | 95 s (stress), 58 s (hospital) | 0.19 s and 0.23 s with pyarrow |
| Full decode, C# | 8–10 s (stress) | 0.49 s on 1 thread, 0.15 s on 8 |
| `markers()` in Python | 4.6–7.6 s, scans the whole scene | reads only the markers channel |
| Encoder cost per frame, stress | 290–390 µs | 108–114 µs off the main thread (custom format); Parquet writer not yet measured |
| Unity main thread per frame, 2,000 movers | 60–120 µs + 1.4–20 ms keyframe spikes | 10–15 µs, no spikes (est.) |

Sizes are for transforms at zstd level 3; level 1 is about 10 % larger and faster.

The recorder already skips unchanged values, so the lossless gain comes from layout and encoding. Today, of the 99 raw bytes of a transform update, 49 are its type name and 20 are protobuf framing.

## Container

The container is MCAP with a `plume` profile. It knows channels, messages, clocks and an index, and nothing about any engine.

- **Channel:** an MCAP channel.
  - Its `message_encoding` is the codec id and version (`unity.v1`, `lsl.v1`, `video/h264`).
  - Its schema record holds the codec's type table.
  - Its metadata names its clock, its source client and its seek kind:
    - *last value* (scene state): load a checkpoint, then the messages after it;
    - *sync points* (video): start at the last keyframe before t;
    - *stateless* (LSL, markers, audio): start at the first row at or after t.
- **Message:** one per channel, type and window (about 1 s, cut earlier by size).
  - It holds a Parquet buffer with rows sorted by entity, then time.
  - `log_time` is the window start on the reference clock. The end time and the raw channel-clock times sit inside the payload.
  - Media use one message per frame.
- **MCAP chunk:** one flush unit of about 1 s. MCAP compression is off, since payloads are already compressed. MCAP indexes its messages by channel and time.
- **Index:**
  - MCAP's summary: chunk and message indexes, statistics;
  - a `plume.index` channel listing each payload's type, time range and entities (Roaring bitmaps);
  - a checkpoint channel.

  Opening a record reads the summary in milliseconds and replaces the `.meta` side file.
- **Crash tolerance:** MCAP checksums each chunk. A file without its summary is repaired by `mcap recover`, losing at most the last flush unit.
- **Assets and metadata:** the asset bundle as an MCAP attachment; session information as metadata records.
- **Tools for free:** `mcap info`, `recover`, `merge`, `filter`, `doctor`. Any MCAP and Parquet reader decodes the payloads without PLUME code. Foxglove shows the timeline, not the scene.

**Multi-client recording.** Clients publish their messages over Zenoh. The server is a Zenoh subscriber feeding one MCAP writer, and never decodes payloads.

- **Sync:**
  - Each client stamps with LSL's steady clock and exposes one LSL outlet.
  - Every 5 s, the server measures it with `time_correction_ex` and writes (collection time, offset, uncertainty, remote time, reset) on a clock channel.
  - Readers fit drift with the pyxdf method.
  - An offset is within 1 ms only when the best round trip is under 2 ms, hence the stored uncertainty.
- **LSL devices** are recorded once, by the server, not by every client.
- **Late join and disconnect:** Zenoh's late-joiner history and resend cache. A joining viewer asks for a checkpoint with a Zenoh query.
- **Offline alternative:** one MCAP file per client, merged with `mcap merge`. Clock offsets still come from LSL during the session.

## Unity codec

The Unity codec replaces the 87 hand-written protos with a type table written once per record, and per-type Parquet messages instead of one protobuf message per sample.

**Data model.**

- **Entities:** GameObjects, components, assets and scenes share one id space of compact u32 ids.
  - Each is declared once with its kind, type, owner and 16-byte GUID. Assets add their local file id and bundle address.
  - Today a component declaration has no type, and Python guesses it from message names.
- **Type table:** each type lists its fields by name, each with:
  - value type, unit, flags (replace whole, keyed list, analysis only);
  - aliases for Unity renames (`drag` → `linearDamping`).

  Enums keep Unity's own values. The table is built from Unity's serialized layout and `GenericBindingUtility` bindings (see Capture), and written as the channel's MCAP schema record.
- **Channel metadata:** Unity version, render pipeline, and the coordinate convention (left-handed, +Y up, metres). Readers convert; the recorder never does.

**Streams inside the codec.**

1. *Structure:* create, destroy, reparent, sibling order and active; row-ordered and applied first.
2. *State:* one Parquet message per type per window, holding only changed rows, sorted by entity, then time.
3. *Events:* UnityEvents, interactions, triggers.
4. *Asset data:* meshes and other large blobs, written once and referenced afterwards (today's `AssetDataReference`, generalised). Plain zstd per attribute; meshoptimizer's codecs are an option for mesh-heavy records (12–18 % smaller).
5. *Checkpoints:* the latest value of every live entity, as Parquet messages on a checkpoint channel. Small fields are inline, large ones are references. Spacing follows a byte budget (≤ 5 % of the data) rather than a fixed cap: at 60 s, a Python seek on the hospital record takes 159 ms.

**Encodings.** Each field's encoding follows its type in the schema; there is no per-chunk search.

- **Floats and vectors:** an optional bit-delta pre-transform (bits minus the previous bits of the same entity, zigzag-folded; about 15 lines), then Parquet byte-stream-split and zstd. It round-trips bit for bit.
- **Ids and times:** Parquet delta packing.
- **Strings:** Parquet dictionaries.
- **Partial rows:** Parquet definition levels.
- **Compression:** zstd level 1 while recording (level 3 is about 10 % smaller); LZ4 for the live profile.
- **Lossy:** opt-in per field and declared in the schema.
  - Positions are rounded to a step computed in double precision. Single precision reached 0.093 mm of error at 1 km.
  - Rotations go through glTF's 16-bit quaternion filter (≤ 0.069°).
- **Parquet pages:** lift pyarrow's 20k-row page default, which made Parquet look 1.8× larger in the first benchmarks.

**Assets.** Meshes, materials and shaders still come from the asset bundle, so a viewer must match the recorded Unity version. Exporting neutral glTF geometry at build time would also give Python meshes for gaze heatmaps; it is optional.

## Live streaming

One Unity codec serves files and live streams through two profiles of the same encoder. A second codec would duplicate the schema and the decoder for what are only different settings. H.264 works the same way: one codec, tuned differently for files and for low-latency streaming.

| Setting | Archive profile (file) | Live profile (stream) |
| --- | --- | --- |
| Unit sent | Chunk of about 1 s, rows grouped by entity | One frame |
| Deltas against | Previous row of the same entity in the chunk; each chunk decodes alone | Previous frame sent on the stream |
| Compression | zstd per column | LZ4 or none |
| Starting point | Checkpoints spaced by byte budget | A checkpoint sent when a viewer joins or asks again after a loss, like a video keyframe request |
| When the network is slow | Never drops data | Merges pending state changes and sends only the latest values; structure changes and events are never dropped |
| Latency | About 1 s | One frame plus the network |
| Size | Smallest | Larger, not yet measured (est. 1.5–3×) |

**What it implies in the architecture:**

- **One capture, several outputs.** The Rust core keeps one scene state and feeds any number of outputs, each with its profile: a file, a recording server, a live viewer. Capture cost on the main thread does not change; each output costs only its encoding, on a worker thread.
- **State allows skipping.** Unlike video, a live output can drop intermediate frames: the latest value of each entity is enough, because replay applies the last value anyway.
- **Two follow modes.** A viewer that accepts about 1 s of latency simply reads archive messages as they are written, and needs no live profile. The live profile is only for frame-level latency. Rewinding during a session needs the archive output.
- **The archive stays the reference.** Each client writes the archive profile (locally, to the server, or both) and adds a live output only when someone watches. The server can rebuild archive messages from a live stream without Unity, since the core decodes both profiles.
- **Transport: Zenoh inside the core.** Archive outputs block on a worker thread, while live outputs merge pending changes. Zenoh queries serve checkpoints and the asset bundle to joining viewers. quinn (QUIC) is the fallback; WebSocket only for a browser viewer.
- **Remote playback of a finished file** needs no live profile: thanks to the index, a viewer can fetch only the messages it needs, for example with HTTP range requests.

## Capture in Unity

On Unity 6, numeric component state is read and written through Unity's own `GenericBindingUtility`, one native call per batch. Hooks only signal "may have changed", and no code is generated for engine types.

**Why this API:**

- It lists a GameObject's animatable properties by serialized path, binds them, and reads or writes them into native arrays, with no reflection, no boxing and no stripping risk.
- It also covers MonoBehaviour fields, HDRP's components included.
- It exists from Unity 2023.1 and is confirmed in the Unity 6 IL2CPP player; Quest is not yet checked.
- It handles numbers only.

The alternatives are worse: reflection boxes values (0.1–1 µs per read), IL2CPP cannot generate code at runtime, and emitting readers as IL would be the most expensive route.

| State | Capture path | Examples |
| --- | --- | --- |
| Structure and events | Existing post-processor hooks, unchanged | create, destroy, parent, active, Play, Emit |
| Transforms | Burst job over `TransformAccessArray` | every moving object |
| Numeric component state (Unity 6) | `GenericBindingUtility` batch read per type, diffed in Burst; simulated types every frame, the others on hooks plus a background sweep | `Light.intensity`, `Camera.fieldOfView`, physics, Animator outputs |
| Non-numeric members, and Unity 2022.3 | Small C# readers, source-generated or hand-written, never raw IL | strings, arrays, object references |
| UI | UGUI and TMP change callbacks as dirty hints | Graphic, TMP text, Selectable values |
| User script fields | Opt-in `[PlumeRecord]`; the post-processor injects a dirty bit on field writes (1–2 ns) | study-specific state |
| Never recorded | Derived, instantiating, editor-only, obsolete members | world transform, `renderer.material`, `mesh` |

- **Which members are state:** a dev-time tool reads Unity's own serialized layout, which for Transform lists exactly its 4 real fields. It replaces most of the 150–300 hand-curated rules. Renames come from the upgrade messages of `[Obsolete]` members.
- **What becomes generic:** about 30 % of today's recorder module code fully, 19 % with small overrides. 46 % stays hand-written because it is algorithmic: transforms, meshes, materials, particles, VFX, animator, blend shapes, audio, LSL, scenes.
- **UI:** today 22 UI modules (2,022 lines) poll every frame; the callbacks make them event-driven.
- **Main thread:** capture fills pooled column buffers and hands them to the core once per type per frame.
  - Checkpoints are built by the core from its own state, so today's 1.4–20 ms keyframe spikes disappear.
  - Deferring the transform job's completion may cause a hidden main-thread stall: to measure.
- **Viewer:** `GenericBindingUtility.SetValues` and one `IJobParallelForTransform` apply state in batches, replacing most of the ~3,200 lines of mechanical player modules. Types the viewer lacks replay as data only.
- **Unity 2022.3** has no `GenericBindingUtility` and has been out of support since May 2025: it keeps today's typed path.
- **Limit kept:** precompiled third-party DLLs are never patched, so their writes are seen only through polling.

## Other channels

In small VR and physiological sessions, non-scene data is 58–61 % of today's files, so it gets its own columnar channels rather than one message per value.

| Channel | Today | v2 |
| --- | --- | --- |
| XR input | Up to 4 kHz, about 146 B per sample, action name and binding repeated each time | Dictionary of actions per message, value columns |
| LSL signals | One sample per value, about 74 B raw for 4 B of data; recorded by every client | Recorded once, by the server. Columns per stream, pcodec for dense signals (ECG: 0.85 B/value). Chunked by value count, since an 8 Hz EDA in 1 s chunks costs about 5 B/value. XDF stream header kept verbatim. |
| Markers | Read by scanning every scene sample | Own stateless channel |
| Audio | Side `.wav` files 4–8× the record's size | PCM captured in Unity, encoded with Opus or FLAC; packets stored as-is |
| Video | Not recorded | H.264 (or H.265, AV1) packets stored as-is, one message per frame, never recompressed |
| Clocks | Single timeline | One clock per channel; offsets from LSL's clock correction with their uncertainty; drift corrected at read time |

**Audio and video channels** follow Foxglove's `CompressedVideo` and `CompressedAudio` conventions, so Foxglove, Rerun and PyAV can play them as they are.

- **Packets:**
  - Video: H.264 Annex B with the SPS/PPS repeated on every keyframe, one image per message, no B-frames (so no separate decode times), and a keyframe flag added by PLUME.
  - Audio: raw Opus packets; AAC only if a hardware encoder forces it.
- **Encoding happens in the core,** since Unity's `MediaEncoder` is editor-only: GPU readback, then FFmpeg (`ffmpeg-next`) on PC or MediaCodec (`ndk`) on Quest.
  - The extra camera render on Quest has an unmeasured GPU cost.
  - Deferring video is an option, as the viewer already re-renders the headset view.
- **Seek:** from the last keyframe before t; a keyframe every 1–2 s bounds the decode.
- **Readers:** PyAV in Python; the Unity viewer remuxes to a temporary MP4 for `VideoPlayer`; export to MP4 or MKV is a remux, never a re-encode.

Eye tracking, hand tracking and physiological devices stay engine-agnostic channels, so any engine's record carries them the same way.

## Reading and seeking

A seek reads only the chunks the index proves it needs, and applies the last value per entity once, instead of replaying every frame since a keyframe.

**Why seeks take 1.2–2.5 s today.** The viewer re-decodes the whole segment from its keyframe into protobuf objects: 62 % of the time, and 660 MB of GC heap per segment. It then applies every intermediate frame through all 54 player modules, about 700 writes per moving transform where one would do. Decompression is only 6 %.

**Seek to t (measured 7–8 ms in C#, 30 ms in Python):**

1. Map t from the reference clock to each channel's clock.
2. Decode the message holding t.
3. Using the `plume.index` entity sets, decode only the older messages that hold the last write of an entity still missing.
4. Take the remaining entities from the nearest checkpoint.
5. Apply the result: one value per entity.

Without checkpoints, step 3 degrades with record length in real scenes (up to 108 chunks, 500 ms in Python on the hospital record). That is why checkpoints stay; their spacing follows a byte budget so a seek stays under 100 ms.

**Viewer playback:**

- The core decodes messages ahead of the playhead into native memory, which C# sees as `NativeArray` views (pointer and length, no Arrow).
- Per frame, a Burst job scatters rows into dense per-entity state. One `IJobParallelForTransform` writes changed transforms, and `GenericBindingUtility.SetValues` the other numeric state. Structure changes apply first.
- Estimated under 1 ms for 21k transforms (not yet measured in Unity). Transform writes run one thread per hierarchy root, so a single-root scene gets one thread.

**Python reads without the core:**

- `mcap` plus pyarrow decode any record in 0.2 s. The package returns Arrow tables per type in (entity, time) order.
- Analyses use Polars:
  - a trajectory in 0.5–3 ms;
  - a 10 Hz resampling of every object in 0.16–0.34 s;
  - a position heatmap in 0.1–0.2 s;
  - joins with ECG or markers in 1–3 ms.
- State at t uses the checkpoint plus the messages after it (about 30 ms).
- Columns stay flat (px, py, pz), since pandas turns vector columns into slow objects.
- World poses (the parent chain over time) and the coordinate conversion live in a small `plume.unity` helper.

## Libraries

One Rust core handles writing, scene state and seeking on top of standard libraries. Readers that only need data use MCAP and Parquet libraries directly, so a record never depends on PLUME code to be read.

| Part | Language | Owns | Built on |
| --- | --- | --- | --- |
| Core | Rust | Scene state, pre-transforms, checkpoints, seek, outputs (file, server, live), clock fitting, media encoding | `mcap`, `parquet` (without Arrow on Quest), zstd, `lz4_flex`, Zenoh, `roaring`, `ffmpeg-next` / `ndk`, `opus`, `meshopt` |
| Unity adapter | C# + Burst | Hooks, `GenericBindingUtility` capture, readers for non-numeric members, column buffers; replay appliers in the viewer | csbindgen |
| Python package | Python | Arrow tables per type, Polars helpers, world poses, XDF export (~550 lines) | `mcap`, pyarrow or arro3, Polars |
| Unreal adapter (later) | C++ | Unreal capture and replay | The core's C ABI, or MCAP and Parquet C++ libraries |
| Godot adapter (later) | Rust | Godot capture and replay | godot-rust |

**Rules that keep it fast and safe:**

- **One table of function pointers:** the core exports a single `plm_api()` returning them, and csbindgen generates the C# side. Static `DllImport`s would bypass the loader.
- **A loader for everyone, not only developers:**
  - Unity cannot unload a native library, and Windows locks loaded DLLs, so package upgrades fail without it.
  - It copies the library under `Library/` with a versioned name, excludes the original from the editor, and shuts the core down before an assembly reload, since native threads survive it. About 100 lines.
  - Players: iOS links statically; Android and Windows load by name.
- **Batch every call:** one call per type per frame, passing column pointers. No callbacks from Rust into C#, which IL2CPP makes fragile.
- **No crash:** a Rust panic is caught at the boundary, which requires `panic = "unwind"` in the build profile.
- **No Arrow in Unity:** C# only needs a pointer and a length; arrow-rs stays behind a feature flag for tools.
- **Stable encodings:** pin codec versions, keep golden files per encoding id, and use only codecs whose newer versions read older data (zstd, pcodec, meshopt).

**Costs:**

- CI builds for Windows, Linux, macOS, Android arm64 and iOS (static).
- Debugging across two languages.
- The APK size added by Zenoh and FFmpeg, still to measure.
- WebGL is out of scope.

The profile is specified in writing with golden files; any MCAP and Parquet reader can decode a record.

## Migration plan

v2 lands beside v1, one phase at a time, each phase shipping something. v1 records stay readable through a converter. The riskiest assumptions are measured first.

0. **Fix today's bugs and measure the risks.**
   - Fix now, in the current format:
     - LSL timestamps are overwritten with the clock correction and the offsets dropped (`LslRecorderModule.cs:346-361`);
     - the XDF export writes one chunk per sample and no clock offsets, so pyxdf cannot re-sync;
     - three Python dependencies are declared but never imported.
   - Quest spike:
     - the core with `mcap`, `parquet` and zstd under IL2CPP (cost per frame, APK size);
     - the editor loader;
     - `GenericBindingUtility` on Quest, and which members it binds;
     - LSL clock correction over Wi-Fi, with its uncertainty.
   - Check: the numbers decide whether the Rust core is confirmed.
1. **Spec, golden files, Python reader (`mcap` + pyarrow), v1 → v2 converter,** reusing today's Python decoders. Ships: Python decoding 250–500× faster on every existing record.
   - Check: the converted stress and hospital records decode to the same states as today (`test_decode_equivalence.py`).
2. **Viewer reads v2 through the core,** converting v1 records automatically on open. Ships: seeks under 100 ms, records open in milliseconds.
   - Check: seek and open times in Unity on both records.
3. **Recorder writes v2:** transforms and structure, then numeric state through `GenericBindingUtility`, readers for the rest, UI callbacks. Removes the dispatcher's sort and the keyframe re-collection.
   - Check: frame cost on Quest; parity with converted records.
4. **Other channels, protobuf removed:** XR input, LSL, markers, audio (Opus or FLAC). Delete the protos, Google.Protobuf, ProtoBurst and the generated code.
   - Check: every current recorder test passes on v2.
5. **Multi-client and live over Zenoh:** recording server, clock channel, live profile, follow mode.
   - Check: two clients align within their measured uncertainty against a ground truth (a photodiode, or a click seen by one LSL device).
6. **On demand:**
   - `[PlumeRecord]`, lossy quantization, video, pcodec for signals, meshopt for meshes;
   - retire the v1 writer (the converter stays);
   - Unreal and Godot adapters come after, on the same core.

## Risks and unverified points

The numbers above come from prototypes on .NET 9 and Python. Nothing has run inside Unity or on Quest yet, which is what phase 0 addresses.

| Risk | Impact | Check or fallback |
| --- | --- | --- |
| Core cost and APK size on Quest (Parquet writer, zstd, Zenoh, FFmpeg) unmeasured | Recording could cost frames; larger builds | Phase 0 spike; fallback: LZ4, and video deferred |
| `GenericBindingUtility` unverified on Quest: which members bind (enums, bools, references), cost per property, main thread only or not | Generic capture covers less than expected | Phase 0; C# readers for whatever it misses |
| Deferring the transform job's completion | Hidden main-thread stall | Measure on Unity 2022.3 and 6000; fallback: complete it in PostLateUpdate |
| Clock accuracy over Quest Wi-Fi unmeasured | Sync claims cannot be defended | Store the uncertainty per offset; ground-truth check in phase 5 |
| Unity renames members across versions | Field names change silently | Alias table from `[Obsolete]` upgrade messages, checked in CI per Unity version |
| Over-capture | Larger records, more main-thread reads | Rules from the serialized layout, per-type poll policy, sweep budget |
| Changes from precompiled DLLs, reflection or visual scripting | A change that comes and goes between two sweeps is missed | Documented limit; poll types known to be written that way |
| Crash loss up to one flush unit (1 s) | Up to 1 s lost on crash, against under 64 KB today | 0.25 s units for +19 % size; flush on pause, quit and exception |
| Parquet footers on sparse types | About +5–10 % at 1 s windows (est.) | Cut sparse types by size, not time |
| Wide types with partial updates, strings, blobs and the lossy path not benchmarked | Sizes may differ from the transform figures | Prototype on Light and Camera in phase 3 |
| Native dependency upgrades | Build or decoding breaks | Pinned versions, golden files per encoding id |
| Privacy of user fields and free text (`InputField.text`) | Sensitive data in records | Opt-in capture, sensitive flag in the schema |
| Assets tie the viewer to the recorded Unity version | No replay across Unity majors | Optional glTF geometry export |
| The stress scene moves its cubes identically | Flattering compression numbers | Size decisions use the hospital record |
