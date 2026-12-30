# Code signing with SignPath Foundation (free)

The workflow in `.github/workflows/build.yml` is ready. Until the variable
`SIGNPATH_ORGANIZATION_ID` exists, all signing steps are skipped and releases are
built unsigned, exactly as before.

## What signing does and does not do

- The installer and `ApnaRecorder.exe` show the publisher **SignPath Foundation**
  instead of "Unknown publisher".
- SmartScreen also looks at how often a file was downloaded without problems. A new
  signed file can still show a warning at first; it fades as downloads add up.
- `ffmpeg.exe` stays unsigned. SignPath allows unsigned open-source programs inside a
  signed installer, but upstream programs must not be signed with the project's certificate.

## Step 1 - before applying

1. Turn on two-factor login for every GitHub account with write access.
2. README must contain the sections "Code signing policy" and "Privacy" (already added).
3. Publish v0.6.0 and let some people use it. SignPath checks that a program has a
   verifiable reputation, so stars, downloads, reviews or posts about it help.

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
| Files to sign | ApnaRecorder.exe, ApnaRecorder-Setup.exe |

## Step 3 - after approval

1. On app.signpath.io, in the project settings:
   - project slug: `ApnaRecorder`
   - signing policy slug: `release-signing`
   - two artifact configurations, slugs `app` and `installer`; paste the content of
     `.signpath/artifact-configurations/app.xml` and `installer.xml`
   - link the trusted build system **GitHub.com** to the project
2. Install the SignPath GitHub App for the repository.
3. Create an API token for a user with submitter permission.
4. In GitHub: Settings > Secrets and variables > Actions
   - secret `SIGNPATH_API_TOKEN` = the token
   - variable `SIGNPATH_ORGANIZATION_ID` = the organization ID from SignPath
5. If SignPath gave the project other slugs, change them in `build.yml`.

## Step 4 - each release

1. Push the tag. The workflow stops twice and waits up to 2 hours each time.
2. Approve both requests on app.signpath.io: first the program, then the installer.
3. The workflow checks both signatures and publishes the release.

## Second free way: Microsoft Store

An app sent to the Microsoft Store as an **MSIX** package is signed by Microsoft for
free and installs without a SmartScreen warning. It needs an MSIX package project, so it
is a separate piece of work. (An EXE installer in the Store must already be signed.)
