# NegaheNO Web Browser

A Windows desktop browser built with Windows Forms and Microsoft Edge WebView2.
Its light lavender toolbar, rounded active tabs and address field, and top-right browser menu are inspired by Firefox's layout while using NegaheNO's own branding and supplied logo. Bookmarks, history, downloads, password management, Google account, and settings are grouped in the application menu at the top right.

## Features

- Tabbed browsing with middle-click tab closing and new-window links opening in a new tab.
- Restored open tabs, active tab, pinned tabs, and tab groups on the next launch.
- Separate named profiles, each with its own WebView2 site data, history, bookmarks, downloads, OAuth state, and DPAPI-protected password vault.
- Temporary private windows use an isolated WebView2 profile and attempt to remove its local data when closed.
- Address bar for HTTPS/HTTP URLs and Google search queries.
- Centered NegaheNO logo loading indicator that smoothly fades between dim and full brightness during page navigation.
- Back, forward, reload, and a one-click bookmark toggle.
- Persistent bookmarks and browsing history, plus a manageable bookmarks toolbar.
- Search open tabs; configurable startup sites, new-tab homepage, search engine, keyboard shortcuts, default zoom, and font size.
- Per-site camera, microphone, location, and notification permission prompts and saved allow/block decisions.
- HTTPS/HTTP connection indication, recent browsing-data clearing, and warnings for executable or unencrypted downloads.
- Reader view, self-contained text-only offline reading copies, visible-area screenshots, and page-text copying.
- Page translation through Google Translate in a new tab (requires a network connection and sends the page URL to that service).
- WebView2 PDF display/download support, print-to-PDF, and profile-local notes linked to downloaded PDFs.
- NegaheNO logo on the new-tab page and as the Windows app icon.
- Google sign-in using OAuth PKCE and a private Google Drive app-data file for bookmarks, history, and search-engine settings.
- Bookmark import from browser-exported HTML or JSON; password import from common browser CSV exports.
- Passwords encrypted locally with Windows DPAPI and intentionally excluded from Google Drive sync.

## Requirements

- Windows 10 or later.
- .NET 10 SDK.
- Microsoft Edge WebView2 Runtime.

## Run

From this directory:

```powershell
dotnet restore
dotnet run
```

## Create a Windows installer

Install Inno Setup 6, then run `packaging\windows\Build-WindowsInstaller.ps1` from PowerShell. The script publishes a self-contained x64 app and creates an installer whose version is read from the project file. It includes Microsoft's signed WebView2 bootstrapper and installs the runtime if it is missing. Without `WINDOWS_SIGNING_PFX` and `WINDOWS_SIGNING_PASSWORD`, local builds remain unsigned and Windows SmartScreen may display an unknown-publisher warning. Release builds must pass `-RequireSigning`.

## Official releases and updates

The public release channel is [GitHub Releases](https://github.com/negahenopchelp-cmd/NegaheNO-Web-Browser/releases). **About & updates** checks the latest stable release and opens its page; it never silently downloads or installs software. Releases are created by `.github/workflows/release.yml` when a `v<project-version>` tag is pushed. The workflow signs the app and installer, verifies their Authenticode signatures, and publishes the installer with a SHA-256 checksum.

A trusted code-signing certificate has not been issued for this publisher yet. Before creating a release tag, obtain an OV/EV code-signing certificate from a recognized certificate authority and add its base64-encoded PFX and password as the repository Actions secrets `WINDOWS_SIGNING_CERTIFICATE_BASE64` and `WINDOWS_SIGNING_CERTIFICATE_PASSWORD`. Never commit the PFX or password. Until those secrets are configured, the release workflow intentionally fails rather than publishing an unsigned release.

Development builds keep their Personal profile at `%LOCALAPPDATA%\NegaheNO Web Browser\browser-data.json`. This release starts with a clean installed profile at `%LOCALAPPDATA%\NegaheNO Web Browser\InstalledV3\`; it does not load test bookmarks from the development profile or older installed profiles. Those older data folders are left untouched. Other profiles remain isolated in their own directories, and the installer explicitly excludes browser profile and diagnostic files. Profile passwords and Google tokens remain protected per Windows user. The browser starts maximized with normal window controls. Unexpected UI-thread errors are logged to `browser-errors.log` in the relevant data root before the app closes.
The original logo image and its derived Windows icon are in `Assets\`.

## Google account setup

Open **Google account → Set up & sync**. The first run guides you through creating a Google Cloud project, enabling the Drive API, configuring the OAuth consent screen, and creating a **Desktop app** OAuth client ID; a direct link to Google Cloud Console is provided. If the consent screen is in Testing, add the Google account you will use as a test user. After you paste the client ID, the browser opens Google's sign-in page and then syncs automatically. Later, use **Sync now** or **Reconnect** from the same panel. Sync merges this profile's bookmarks, history, and search preference with the browser's private Google Drive app-data file; this file may not appear in the normal My Drive view and uses your account quota. The app does not import Chrome Sync data automatically: export Chrome bookmarks as HTML and use **Bookmarks → Import bookmarks**. Passwords remain protected on this PC and are never uploaded.

This app does not connect to Chrome Sync or Google Password Manager. It does not import password exports directly from Chrome or Google; use a browser's CSV export. Google Drive browser-data files are profile-specific.

## Browser-engine and distribution limits

- Private windows use temporary, separately stored WebView2 user data; site data is removed when the window closes, but a failed OS/file cleanup is surfaced. Private-window downloads also live in that temporary folder.
- Offline saves are text reading copies: original scripts, images, and interactive content are not included. Reader mode extracts the main/article text.
- PDF files can be viewed using WebView2's built-in viewer, downloaded, opened in the configured PDF app, and printed to PDF. WebView2 does not expose a PDF annotation API; notes saved in this app are separate from the PDF document.
- Translation uses the external Google Translate website rather than a built-in translation engine. Some sites may block proxy translation.
- The displayed version comes from the installed assembly. Automatic updates are deliberately not enabled: this folder build has no official release endpoint, signed installer, or trusted update manifest. Those publisher-controlled components are prerequisites for securely checking and applying updates.
- The connection indicator reports whether a site URL uses HTTPS; WebView2 enforces its TLS behavior. It is not a separate certificate-inspection or malware-reputation service.

## Focused integration checks

```powershell
dotnet run --project .\Tests\NegaheNO.WebBrowser.Tests.csproj --configuration Release
```
