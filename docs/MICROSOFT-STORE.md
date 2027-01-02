# Microsoft Store package (MSIX)

Every build on GitHub also makes the Store package. Microsoft signs it after the check, with every file inside. That is why the
Store version should also run on PCs with Smart App Control. The normal installer stays as it is.

| Artifact on GitHub Actions | For |
|---|---|
| `ApnaRecorder-Store-v0.8.2` | **Partner Center.** Unzip the artifact and upload the `.msix` inside. It cannot be installed directly, because it is not signed yet. |
| `ApnaRecorder-Store-TEST-v0.8.2` | A test on an own Windows 11 PC, see below. Never upload this one. |

## Identity and name

`store/identity.json` has the values from Partner Center (Product identity). Repository variables on GitHub come first when they are set:
`STORE_IDENTITY_NAME`, `STORE_PUBLISHER`, `STORE_PUBLISHER_NAME`, `STORE_DISPLAY_NAME`.

`DisplayName` must be exactly the name that is reserved in Partner Center (Product management > Manage app names), with the same capitals and
spaces: `ApnaRecorder | Screen Recorder, Video Editor with Cam`.

## Version

The Store does not accept a version that starts with 0, and the fourth number must be 0. So the first number is one higher:

| ApnaRecorder | Package |
|---|---|
| 0.8.2 | 1.8.2.0 |
| 0.8.3 | 1.8.3.0 |
| 1.0.0 | 2.0.0.0 |

The app itself still shows 0.8.2. Every upload needs a higher version than the last one.

## Test on an own PC (Windows 11)

1. Download and unzip the artifact `ApnaRecorder-Store-TEST-v…`.
2. Right-click Start > **Terminal (Admin)**, go to the folder and run:

   ```powershell
   Add-AppxPackage -Path .\ApnaRecorder-Store-TEST-v0.8.2.msix -AllowUnsigned
   ```

3. Start **ApnaRecorder (Store test)** from the Start menu. It can be installed next to the normal version.
4. Remove it afterwards:

   ```powershell
   Get-AppxPackage ApnaRecorder.StoreTest | Remove-AppxPackage
   ```

This package is not signed. A PC with Smart App Control can block it, and that says nothing about the Store version. For a test there, publish
the first version in Partner Center for a **private audience** (Pricing and availability > Visibility) and install it from the Store on that PC.

## Upload

1. Partner Center > the app > Start submission > **Packages**: upload `ApnaRecorder-Store-v0.8.2.msix`.
2. **Properties**: category Photo & video or Utilities & tools. Personal information: **Yes**, because the app can use camera and microphone.
   Privacy policy: `https://github.com/thepiratepcofficial-a11y/ApnaRecorder/blob/main/docs/PRIVACY.md`
3. **Store listing**: description and at least one screenshot of the real app. Icons are ready in `store/listing`. The side panel, drawing tools and live webcam window are in screenshots too: start a recording and press Shot (tick "Side panel + drawer in screenshot", on by default).
4. **Submission options**: Microsoft asks why the app needs `runFullTrust`. Text to paste:

   > ApnaRecorder is a classic Win32 desktop application (.NET Windows Forms) packaged as MSIX. It needs runFullTrust because it records the
   > screen with Desktop Duplication and Windows Graphics Capture, records system sound and microphone with WASAPI, starts its bundled
   > video encoder (ffmpeg.exe) as a separate process, uses global keyboard shortcuts to start and stop a recording, and saves videos in the
   > folder the user chooses. It needs no administrator rights, installs no drivers or services, and does not connect to the internet.

5. **Notes for certification**, text to paste:

   > No account is needed. Press "Start recording". The window minimizes, a 3 second countdown runs, then recording begins. Press Ctrl+Shift+S
   > or Stop to finish. The video is saved in Videos\ApnaRecorder. "Edit video" opens the editor. A microphone and a webcam are optional.

The first check can take several days, because of `runFullTrust`.

## What is different inside the package

- Settings and the last report are in `%LocalAppData%\Packages\<package>\LocalState`, and Windows deletes them with the app. Settings of
  a normal installation are taken over once.
- Only the `ffmpeg.exe` of the package is used. Nothing is written into the program folder.
- Camera and microphone have an own switch for ApnaRecorder in the Windows settings.
- `graphicsCaptureWithoutBorder`: without it Windows 11 draws a yellow border around the recorded screen (never in the video).

## Files

| File | What |
|---|---|
| `store/AppxManifest.xml` | Manifest with placeholders |
| `store/identity.json` | Values from Partner Center |
| `store/Assets` | Logos in all sizes, drawn by `scripts/make-store-logos.py` |
| `scripts/build-msix.ps1` | Makes both packages; also works on a PC with the free Windows SDK |
| `src/ApnaRecorder/StorePackage.cs` | Everything the app does differently inside a package |
