# Beamly job list

## Next

- [x] Stream a single RAW file to a separate Windows destination. Verified IMG_1100.CR2 over Wi-Fi against the SD card reference by SHA-256.
- [x] Test interrupted transfers, hash failures, temporary file cleanup and overwrite protection.
- [x] Support multiple selected files in one camera session to avoid reconnecting and rescanning after each download.

- [x] Compare `07_04_2026\IMG_0268.CR2` with the separate Wi-Fi download. All 22,151,168 archived bytes match the start of the 28,857,998-byte download. The archive is missing the last 6,706,830 bytes. Both files preserved.
- [ ] Independently verify the IMG_0268 download against the SD card before retiring the truncated copy.

## Archive comparison

- [x] Prefer the same filename in the capture date folder (`dd_MM_yyyy`). Keep other candidates visible and flag ambiguous matches if the date is unavailable.
- [x] Detect appended Canon metadata in larger local CR2 files. Check for `CANON OPTIONAL DATA` at the camera-reported byte offset and validate the header, footer and declared length against the actual trailing bytes. Report valid blocks as **Canon metadata appended**. Keep malformed or unrecognised differences flagged. Only claim byte verification after comparing the original bytes.
- [x] Test with the two IMG_1100 reference files, truncated and malformed blocks, and unrelated same-name files. All 344 larger files passed the trailer checks.

## Desktop

- [x] Add Windows inventory, offline report comparison, filters and selected or missing downloads.
- [x] Add cancellation and retry for interrupted batches.
- [x] Add paged camera thumbnails and selection across pages. Verified the camera thumbnail against IMG_1100.CR2.
- [x] Add Armour thumbnail frames and a Camera tab with a direct shortcut.
- [x] Verify device properties and SD card readings on the physical 80D over Wi-Fi. Model, device version, serial and storage returned. Clock and battery values unavailable in this test.
- [x] Read battery and clock on the physical 80D. It refuses GetDevicePropValue, so battery comes from the 0x5001 descriptor's current value (93%). The clock is EOS property D113 from GetEvent after enabling remote and event modes. D17C holds UTC; the test camera showed local time an hour ahead and about five minutes fast.
- [x] Discover an EOS 80D over SSDP and verify its device description. Test automatic address changes and the Settings override.

- [x] Industrial Windows interface with rotating wireframe, single-session Download, Info and inline archive editing.
- [x] Set the camera clock over Wi-Fi. Verified on the 80D: SetDevicePropValueEx (0x9110) on D17C took the clock from 1 h 0 min 31 s slow to within 2 s; turning off the camera's summer time keeps UTC and moves the displayed time.
- [x] Ask before copying when the camera battery is below 25%.
- [x] Safe-to-format check with SHA-256 re-verification of downloaded archive copies.
- [ ] Try discovery and transfers on another EOS body.
