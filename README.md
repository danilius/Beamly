# Beamly

[Job list](TODO.md)

Beamly reads Canon EOS cameras over Wi-Fi without EOS Utility. It is developed and tested on the EOS 80D; other EOS bodies with Canon's smartphone Wi-Fi connection are recognised but untested. Inventory and single and batch RAW downloads were tested on an 80D using the Windows CLI. The Android app (tested on a Pixel 10 with Android 17) scans the camera, downloads to the phone gallery or a chosen folder, browses thumbnails, checks whether the card is safe to format and reads or sets the camera clock, over home Wi-Fi, the phone's hotspot or the camera's own Easy connection network.

## Download

| App | Release | |
|---|---|---|
| **Android** (8 or later, 64-bit) | [Beamly for Android 1.0.0](https://github.com/danilius/Beamly/releases/tag/android-v1.0.0) | Download the APK on your phone and open it. |
| **Windows** (64-bit) | [Beamly for Windows 1.0.1](https://github.com/danilius/Beamly/releases/tag/windows-v1.0.1) | Download the `.exe` and run it; .NET is included. |

New to Beamly? The [wiki](https://github.com/danilius/Beamly/wiki) explains how to connect the camera and use each app.

## Windows desktop

Beamly looks for a Canon EOS camera on startup and when a camera operation needs a fresh address. It checks the saved IP, sends SSDP discovery requests and listens for local announcements. The app verifies the model in the camera's UPnP description and remembers its unique ID for future IP changes. **Found** means the camera was discovered. Beamly then connects to read camera information and load thumbnails in the background. Download and Info take priority over background previews.

To search manually, wake the camera in **Connect to smartphone** mode and choose **Settings → Discover**. If multiple cameras appear, select the address and press **Save**. You can also enter the address manually. The search uses local IPv4 Ethernet and Wi-Fi interfaces. It does not sweep the subnet. The app checks again on demand rather than continuously polling the camera.

Build with `dotnet publish Desktop -c Release` and open `Desktop\bin\Release\net10.0-windows\publish\Beamly.exe`. Requires the .NET 10 Desktop runtime. Wake the camera and reconnect its saved smartphone profile if it has timed out.

- **Download** scans and immediately copies missing files in one session. You can skip Info. Each batch uses dated dd_MM_yyyy subfolders (Undated when unavailable). Existing files are preserved, including suspected partial copies. After a failure, retry Download to find the files still missing.
- **Info** refreshes the inventory and opens Files without copying. **Details** shows the latest comparison and scans automatically if needed.
- **Change** makes the path editable. Type the path or use **Browse**, then press **OK** or Enter to remember an existing folder. Escape cancels.
- The gear opens camera IP settings. The wireframe rotates during live operations and on hover when Windows animations are enabled.
- **Downloaded** lists files saved in this app session, newest first. Each row appears once the completed file is in its destination. Closing the app clears this list.
- **Cancel** or Esc interrupts scans, previews and downloads. Completed files stay in place. The current temporary file is removed. Press Download again to pick up missing files, starting the interrupted file from the beginning.
- **Files** puts flagged entries first. Choose **Needs review** to isolate them, or select rows and choose **Save selected to** for separate copies.
- **Details → Thumbnails** shows 12 files per page. Previews appear as they arrive, with priority given to the current page. Tick images across pages and use **Download selected** to choose a destination for the originals. Previously viewed pages are cached in memory. Refresh clears the cache and selection. The main Download button always copies missing files, independent of the selection.
- **Camera** reads a snapshot of the camera body and card over Wi-Fi. Click the camera name in the title bar to open the latest snapshot. Use **Refresh camera** for a new reading. The device version is shown as reported by the camera. Battery, clock and card values depend on what the camera exposes in its current mode. Unavailable values are left unestimated. On EOS bodies the tab also shows how far the camera's UTC clock is from this PC and the camera's time zone. **Set camera clock** writes this PC's time to the camera after you confirm; the camera's time zone and daylight saving settings are not changed.
- **Download** reads the camera battery after scanning. Below 25% it asks before copying starts.
- **Safe to format?** in Files checks the latest scan: every camera file must have an archive copy that matches by name and size. Files Beamly downloaded are re-hashed and must still match the SHA-256 recorded at download time (`downloads.tsv` in the settings folder), so later damage to an archive copy is caught. Files archived before Beamly recorded hashes are matched by size only, and the summary says how many.
- Saving selected files starts a new session and checks their names, dates and sizes again. Existing files are never replaced. Use a separate destination for a second copy.

## CLI batch and offline comparison

```powershell
dotnet run --project Cli -- batch 192.168.1.68 downloads\new IMG_1100.CR2 IMG_0268.CR2
dotnet run --project Cli -- missing 192.168.1.68 "F:\EOS downloaded images"
dotnet run --project Cli -- recheck Cli/bin/Report/net10.0/results.txt "F:\EOS downloaded images"
```

The missing command copies files marked Missing, including dated photos whose filename appears only in folders for other dates. Use an ordinary scan first to preview. Recheck only reads the report and archive.

## Download one file on Windows

From the project root, substitute your camera IP and an unused output path.

```powershell
dotnet run --project Cli -- download 192.168.1.68 IMG_1100.CR2 downloads\test.CR2 ref\IMG_1100.CR2
```

The final argument is optional. Supply an original SD card copy to require an exact SHA-256 match. Without it, Beamly checks the transfer length and camera response and prints the saved file's hash. An edited archive file can have a different hash.

Each invocation opens a new session and scans for a unique filename. If the camera disconnects between commands, reconnect using its saved smartphone profile. Transfers stream to a temporary file beside the destination. On a handled failure Beamly removes the temporary file. It never overwrites a destination. Retry from the beginning after an interruption.

## First scan

1. On the 80D enable Wi-Fi/NFC, choose Wi-Fi function, Connect to smartphone, then register a new connection. For home Wi-Fi select the network option, choose your router and join the same LAN as the PC or phone. For a direct connection use Easy connection. On Android, enter the camera's network name and password under **Settings → Camera Wi-Fi (direct)** and choose **Join camera Wi-Fi**: Beamly holds that network and rejoins it if it drops, so Android does not switch back to a network with internet. The 80D shows the Easy connection password only when you edit that connection's settings on the camera, not on the connection screen.
2. Leave the camera waiting for a connection. Close any other camera clients. Find the camera IP in the router client list. On the direct hotspot try the gateway IP shown in the phone's Wi-Fi details.
3. Open Cli.exe on Windows (.NET 10 runtime, keep its publish folder intact), or install the debug-signed APK on a 64-bit Android 8+ device. Enter the IP. Leave the archive blank for a first inventory. Approve Beamly on the camera if prompted and allow access to all images. Each installation stores a separate client ID.
4. Check a known CR2 and JPEG against the card. Then run again with the parent archive folder selected. Android uses the system folder picker for phone storage or an installed document provider. It cannot automatically see a PC drive.
5. If pairing fails, note the exact message and camera screen. Check both devices are on the same network without wireless client isolation. The prototype uses PTP/IP TCP port 15740 and standard storage, handle and object info operations. Canon-specific negotiation may still be needed.

When a capture date is available, Beamly looks for the filename in its corresponding `dd_MM_yyyy` folder. If the only same-name files are in folders for different dates, Download copies the camera file into its own date folder. A same-name file in a folder without a recognized date still triggers Other folder review if the dated copy is absent. Multiple eligible paths are ambiguous. A match means equal byte counts for the chosen candidate. It does not prove identical content. The CLI shows alternative paths below the preferred path. Windows skips links and junctions.

For larger CR2 files, Windows checks the observed Canon optional data header and footer, declared lengths and end markers. A valid trailer does not establish whether the original bytes changed. A shorter copy is flagged as possibly incomplete. Neither classification is automatically downloaded. Keep the card until the archive is independently verified.

## Development

Run from the project root with .NET 10. Android requires the .NET Android workload, SDK 36 and JDK 21.

    dotnet run --project Tests
    dotnet run --project Cli -- 192.168.1.42 "F:\Photography"
    dotnet publish Cli -c Release
    dotnet build Phone -m:1

Tests use a loopback camera simulator and a temporary archive. The simulator tests packet handling and comparison, not hardware compatibility.

[Canon 80D wireless manual](https://gdlp01.c-wss.com/gds/7/0300022727/01/EOS_80D_Wi-Fi_Instruction_Manual_EN.pdf)

