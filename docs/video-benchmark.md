# Screen-sharing codec benchmark (October 2026)

Goal: the sharpest possible Word / Excel text on 15 old student PCs over slow Wi-Fi, with a weak teacher PC.
These measurements are why `ScreenCaster.BuildArguments` uses the settings it does.

## Method

- Bundled FFmpeg 8 (gyan essentials, the one in the installers).
- Lossless 15 fps reference clips (FFV1): a Word-like page and an Excel-like grid at 1920×1080, and the real
  958×956 Explorer screenshot from the blurred-screen report. Each clip is still, then scrolls for 2 s, then is still again.
- Each variant is encoded, decoded, scaled back to the screen size like ffplay does, and compared with the
  reference using SSIM (1.0 = identical, computed in RGB so chroma loss counts).
- Bitrates are taken from the packet sizes. CPU was measured on a Ryzen 5 5600G with x264 limited to 2 threads. The
  "i3" figures multiply that by ~1.8, a rough estimate, not a measurement on an i3.

## 1. Why the shared screen was blurred

| Clip | Old: scaled to 720p, then stretched back | Native resolution, same settings |
|---|---|---|
| Explorer 958×956 | 0.916 | **0.980** |
| Word 1080p | 0.918 | **0.970** |
| Excel 1080p | 0.707 | **0.836** |

Scaling down and then back up was the main cause. Fixed: the medium preset now sends any screen up to 1080p at its own size.

## 2. Key frames every 2 s made text pulse

With a key frame every 2 s and a 1.5 Mbit buffer, each 1080p key frame is larger than the buffer. It arrives
starved (blurry), the next P-frames sharpen it, and 2 s later it starts again. On a 30 s clip that is still
after 6 s, values measured on the last 10 s:

| Settings (libx264, CRF 23, cap 1.5 Mbps) | Excel: bitrate still | SSIM last 10 s (min) | SSIM 1 s after scroll |
|---|---|---|---|
| ultrafast, key frame every 2 s (old) | 1500 kbps | 0.898 (**0.636**) | 0.747 |
| ultrafast, key frame every 10 s | 590 kbps (peaks 4.4 Mbps) | 0.999 (0.996) | 0.772 |
| ultrafast, intra refresh 5 s | 1128 kbps | 0.999 (0.999) | 0.749 |
| superfast, intra refresh 5 s (**chosen**) | **746 kbps** | **0.999 (0.999)** | 0.915 |
| superfast, intra refresh 10 s | 533 kbps | 0.999 (0.999) | 0.988 |

The Word clip behaves the same way: the old settings gave 0.989 (min 0.942) at 1.5 Mbps, the chosen ones 0.999 at 676 kbps.

**Intra refresh** sends a column of fresh blocks that sweeps across the picture over the refresh period, instead of
whole key frames. There are no bitrate spikes, which suits Wi-Fi, and a PC that lost packets or joins late heals
within one period. A join test (decoding from the middle of the stream) shows a clean picture after at most one period.
5 s was chosen over 10 s so that recovery after Wi-Fi losses stays short. Real key frames at 0, 0.5 and 1 s, then
every 2 s until 10 s, let every student start at once, including a slow PC that joins the multicast a moment late
and those that fall back to the TCP relay after 3 s.

## 2b. Time until the picture appears

Measured from starting ffmpeg to ffplay showing its first frame (Ryzen 5600G, 1920×1080, gdigrab + libx264):

| Settings | First picture |
|---|---|
| ffplay `-fflags nobuffer -probesize 32768 -analyzeduration 1000000` (old) | 2.3 s |
| same, key frame every 0.5 s | 0.8 s |
| ffplay without `nobuffer`, `-probesize 32 -analyzeduration 0` (**chosen**) | **0.28 s** |
| chosen, player started 0.7 s late | 0.82 s (old: 2.3 s) |

`-fflags nobuffer` only changes stream probing (`avformat_find_stream_info`): it throws away the packets read
while probing, which here is the first key frame, so the picture waited for the next one. It has no effect on
latency once playing.

Encoder CPU at 1080p15 on Excel content, 2 threads: ultrafast 8 %, **superfast 13 %**, veryfast 16 % of one
5600G core (roughly 15 / 25 / 30 % of one i3-4xxx core). Decoding is under 3 % of one core for every variant.

## 3. What the other options give

| Option | Result | Verdict |
|---|---|---|
| yuv444p (full colour resolution) | Explorer UI 0.972 vs 0.960; Word/Excel no better; decode ×2; no hardware decoder | not worth it |
| CRF 18 instead of 23 (key frame every 2 s) | slightly worse at the same cap (Word 0.968 vs 0.970): the cap, not the CRF, limits quality | no |
| No bitrate cap | Excel 0.957, but scrolling peaks at 12–18 Mbps | too much for Wi-Fi |
| FFV1 / Ut Video / x264 lossless | 1080p still text ≈ **21–30 Mbps** per copy | recording only, not live sharing |
| AMD h264_amf (hardware), CBR | 0.9999 SSIM, but CBR spends the full rate on a still screen; key frames every 5 s: 1499 → 913 kbps | hardware GOP is now 5 s |
| VNC / Tight encoding (UltraVNC, Veyon) | very sharp, very light on still text, but one TCP stream per student | 15× the traffic of one multicast stream while anything moves |

The attachment's proposed command (`-crf 30 -profile:v baseline -g 24 -video_size 1280x720`) combines the
two problems measured above: low resolution and short key-frame intervals. Baseline profile also gives up CABAC,
which typically costs 10–15 % more bitrate for the same quality (not measured here).

## Settings now used (software encoder)

```
-c:v libx264 -preset superfast -tune zerolatency -sc_threshold 0
-g <5 s> -intra-refresh 1 -force_key_frames expr:lt(t,10)*gte(t,if(lt(n_forced,3),0.5*n_forced,2*(n_forced-2)))
-crf 23 -maxrate <preset> -bufsize <preset>
```
plus native resolution up to the preset height (1080 for "medium"), cropped to even dimensions.

End-to-end check (VirtualBox, teacher Win10 958×957 → student Win7 via multicast): the student's screen matches
the teacher's at SSIM 0.95, with text visually identical. The remaining difference is a 1-pixel shift from the
odd height.

## 4. Experimental: Windows Desktop Sharing API (RDP) instead of H.264 (November 2026, branch exp/rdp-sharing)

Teacher = RYZEN-PC (local harness, 1.3.47), students = Client2 (Win10 VM) and W7-NOT-LITE-32 (Win7 32-bit VM), unicast.
A test window on the teacher showed a still text page, the same page scrolling at 60 px/s, then moving shapes on a
gradient (like a video). Data = bytes received by each VM's network card over 30 s; teacher CPU = harness + ffmpeg
processes, % of one core (Ryzen 5 5600G). "dir615" = clumsy limiting both VMs together to 500 KB/s (≈2 Mbps each),
20 ms delay, 1 % loss, 8 % short stalls.

| Network | Scene | RDP per PC | Video per PC | Teacher CPU RDP / video |
|---|---|---|---|---|
| LAN | still text | **6–9 kbps** | 761 kbps | 0.9 % / 22 % |
| LAN | scrolling | 4.0–12.4 Mbps | 1.65 Mbps | 39 % / 23 % |
| LAN | motion | 14–15 Mbps | 1.65 Mbps | 107 % / 29 % |
| dir615 | still text | **1 kbps** | 770 kbps | 0.8 % / 20 % |
| dir615 | scrolling | 1.3–1.5 Mbps | 1.2–1.35 Mbps | 13 % / 21 % |
| dir615 | motion | 1.3–1.4 Mbps | 1.4–1.45 Mbps | 5 % / 27 % |

Delay while scrolling under dir615 (clock drawn on the teacher screen vs time of the VM screenshot):
RDP 1.3–2.4 s (≈2.0 s), video 1.9–3.0 s (≈2.65 s).

- Text stays sharp with RDP on both students, including Windows 7 32-bit (16-bit colour gives a slight tint to light grey).
- RDP has no cap of its own: on a fast LAN it uses whatever is free while things move (up to 15 Mbps per PC and a
  whole core on the teacher for full-screen motion). On a limited link it adapts by itself (fewer updates), and the
  teacher CPU drops.
- Still screens (slides, Word, code: most of a lesson) cost almost nothing, against ~0.77 Mbps per PC for H.264.
  For 15 PCs that is ~11.5 Mbps saved on the shared Wi-Fi.
- Not measured yet: 15 real PCs at once on the real DIR-615, a weak (i3) teacher PC, video playback quality.

### 4b. Capping RDP per student

RDP's own `FrameCaptureIntervalInMs` property changed nothing (LAN, motion: 13–19 Mbps per PC at 15, 5 and 2
captures/s). Policy-based QoS (Windows throttle on the port) needs administrator rights. So RDP now listens on
47707 and the students go through a relay in the teacher program (47706). The relay passes RDP's bytes unchanged
and paces what goes to each PC to the quality preset's bitrate (low 0.8, medium 1.5, high 3 Mbps). It keeps small
socket buffers (8 KB from RDP, 16 KB to the student, 0.1 s burst), so RDP feels the limit at once.

LAN, medium (1.5 Mbps cap):

| Scene | RDP per PC | Teacher CPU |
|---|---|---|
| still text | 9–11 kbps | 0.9 % |
| scrolling | 1.58 Mbps | 13 % (uncapped: 39 %) |
| motion | 1.58 Mbps | 9 % (uncapped: 93–107 %) |

Delay, by the clock drawn on the teacher screen:

| Case | RDP | Video |
|---|---|---|
| Whole page changes (next slide) | 0.4–0.8 s | 0.4–0.8 s |
| Continuous scrolling, LAN, 1.5 Mbps cap | 1.0–2.4 s | ≈0.3 s |
| Continuous scrolling, LAN, 3 Mbps cap | 1.5–2.7 s | — |

With larger relay buffers (64 KB+, 0.25 s burst) the Win7 student was 4.7–6.4 s behind. The scrolling delay does
not come from the cap: it is the same at 3 Mbps and under the DIR-615 simulation (≈2 s).
Worst case for 15 PCs all moving: 15 × 1.5 = 22.5 Mbps (fine on a 100 Mbps cable network); still screens ≈0.

## 5. Video share delay on a link barely faster than the stream (December 2026, 1.3.58)

Reported: video share 2 s+ behind on the classroom Wi-Fi (network test 3: a bit over 1.5 Mbps per PC), RDP fine.
Two causes:

- **Buffers hid congestion as delay.** Per PC the teacher kept a 300-chunk queue (395 KB) + 256 KB TCP send buffer,
  the student a 512 KB receive buffer: 3–6 s of video at 1.5 Mbps. On a link only as fast as the stream (1.5 Mbps of
  video is ~1.65 Mbps on the wire) a backlog never drains.
- **ffplay never catches up.** From a pipe it paces frames by timestamps at exactly 1× (its catch-up only runs for
  rtp/udp inputs), so whatever was buffered when the first picture appeared, or after a stall, stays as delay.

Changes: teacher queue ~0.4 s of the preset, send buffer 32 KB, video at 90 % of the preset (so the preset is what
goes on the wire), VBV 0.5 s instead of 1 s, `-async_depth 1` for QSV; student receive buffer 64 KB (UDP 256 KB),
ffplay `-vf setpts=0` (shows each frame when decoded; `setpts` added to build-ffmpeg.sh — older ffplay builds reject
the option, so the student checks `ffplay -filters` first).

Local bench (RYZEN-PC, ddagrab 960×1080, text scrolling at 120 px/s, medium preset, libx264; the receiver reads
through a token bucket with 8 %/60 ms stalls, "Wi-Fi" adds 1 %/100 ms chance of a 0.4 s stall; delay decoded from a
binary clock in both pictures, 4 samples/s):

| Link | Old | New teacher, old students | New (both) |
|---|---|---|---|
| 1.6 Mbps | 0.87 s (max 1.05) | — | **0.21 s** (max 0.25) |
| 1.6 Mbps + Wi-Fi stalls, 60 s | 1.90 s median, rising to 3.3–3.6 s | 0.49 s (max 0.59) | **0.22 s** (max 0.59) |
| 2.5 Mbps + Wi-Fi stalls | 0.43 s | — | **0.21 s** |

No queue was dumped in any new run (video 1425 kbps on the wire). The new 32-bit ffplay was checked on
W7-NOT-LITE-32 (Windows 7 SP1 x86): lists `setpts` and plays with `-vf setpts=0`.
