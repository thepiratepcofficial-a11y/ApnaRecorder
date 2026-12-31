# Code signing with SignPath Foundation (free)

The workflow in `.github/workflows/build.yml` is ready. Until the variable
`SIGNPATH_ORGANIZATION_ID` exists, all signing steps are skipped and everything is
built unsigned, exactly as before.

## Why: Smart App Control

Windows 11 has a protection called Smart App Control. Where it is switched on, a program only
runs when it has a digital signature from a certificate Windows trusts, or when Microsoft already
knows the file. It looks at **every** program and library, not only at the installer. That is why
an unsigned ApnaRecorder can be installed (even as administrator) and is blocked afterwards.

What v0.7.3 does about it:

- The workflow can sign the installer, `ApnaRecorder.exe` and the uninstaller in one go, and it lists the
  signature of every `.exe` and `.dll` in the package. The .NET libraries are signed by Microsoft.
- The installer finds out if Smart App Control is on, starts each program once from a temporary folder, and
  stops with a clear message when Windows blocks one. Nothing is installed then.
- Nobody is asked to switch a protection off.

**Not solved yet:** as long as there is no certificate, the block itself stays. It counts as solved only after a
signed build has been installed and started on a PC that blocked the unsigned one.

## The open question: ffmpeg.exe

The rules of SignPath Foundation (<https://signpath.org/terms>) allow the certificate for programs built from the
project's own source. Unsigned open-source programs from others may be *inside* a signed installer, but
are not signed themselves. `ffmpeg.exe` is FFmpeg with our patches, built from source by our workflow. So
**ask SignPath about it in the application**, for example:

> ApnaRecorder ships its own build of FFmpeg (LGPL). It is compiled from source in our GitHub workflow with the
> patches in `scripts/ffmpeg-patches`. Windows Smart App Control blocks unsigned executables, so the
> app does not work on such PCs if only our main program is signed. May we sign this file with the project certificate too?

- If they agree: add the artifact configuration `app-and-ffmpeg` and set the variable `SIGNPATH_SIGN_FFMPEG` = `true`.
- If they do not agree: leave the variable out. Then Smart App Control can still block `ffmpeg.exe`,
  the installer says so, and the Microsoft Store (below) is the way that covers every file.

## Step 1 - before applying

1. Turn on two-factor login for every GitHub account with write access.
2. README must contain the sections "Code signing policy" and "Privacy" (already there).
3. SignPath checks that a program is really used, so stars, downloads, reviews or posts about it help.

## Step 2 - apply

Open <https://signpath.org/apply> and give:

| Field | Value |
|---|---|
| Project | ApnaRecorder |
| Repository | https://github.com/thepiratepcofficial-a11y/ApnaRecorder |
| Licence | MIT |
| Download page | https://github.com/thepiratepcofficial-a11y/ApnaRecorder/releases |
| Build system | GitHub Actions, GitHub-hosted runners only |
| Description | Free and open-source HD screen recorder for Windows. No ads, no tracking, no licence key. |
| Files to sign | ApnaRecorder.exe, the uninstaller, ApnaRecorder-Setup-v….exe; question about ffmpeg.exe, see above |

## Step 3 - after approval

1. On app.signpath.io, in the project settings:
   - project slug: `ApnaRecorder`
   - signing policy slug: `release-signing`
   - artifact configurations with the slugs `app` and `installer` (and `app-and-ffmpeg` if allowed); paste the
     content of the files in `.signpath/artifact-configurations/`
   - link the trusted build system **GitHub.com** to the project
2. Install the SignPath GitHub App for the repository.
3. Create an API token for a user with submitter permission.
4. In GitHub: Settings > Secrets and variables > Actions
   - secret `SIGNPATH_API_TOKEN` = the token
   - variable `SIGNPATH_ORGANIZATION_ID` = the organization ID from SignPath
5. If SignPath gave the project other slugs, change them in `build.yml`.

## Step 4 - test a signed build before the release

1. GitHub > Actions > "Build ApnaRecorder (Windows)" > Run workflow > tick **Sign this build**.
2. The workflow stops twice and waits up to 2 hours each time. Approve both requests on app.signpath.io:
   first the programs, then the installer.
3. Look at the step "Check the signature of every program and library": only `ffmpeg.exe` may be unsigned (or nothing).
4. Install the result on the PC that blocked the unsigned version. Start it, record, save, open the editor, export.
   Only then say that the problem is solved.

## Step 5 - each release

Push the tag and approve both requests again. The workflow checks all signatures and publishes the release.

SmartScreen also looks at how often a file was downloaded without problems. A new signed file can still show a
warning at first; it fades as downloads add up.

## Second free way: Microsoft Store

An app sent to the Microsoft Store as an **MSIX** package is signed by Microsoft, with every file inside, so Smart App
Control lets it run. The account for a single developer is free in most countries, but Microsoft checks an
identity document. It needs an MSIX package project, so it is a separate piece of work. (An EXE installer in the Store must
already be signed.)
