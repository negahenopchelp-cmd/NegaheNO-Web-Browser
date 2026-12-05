using System.Text.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Net.Sockets;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace NegaheNO.WebBrowser;

internal static class Program
{
    private static BrowserApplicationContext? _context;

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleUiThreadException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            if (e.ExceptionObject is Exception exception)
                BrowserDiagnostics.TryLog(exception, BrowserForm.DataRootFolder, out _);
        };
        _context = new BrowserApplicationContext();
        Application.Run(_context);
    }

    private static void HandleUiThreadException(Exception exception)
    {
        var logPath = BrowserDiagnostics.TryLog(exception, BrowserForm.DataRootFolder, out var logError);
        if (logPath is not null)
        {
            try
            {
                MessageBox.Show(
                    $"The browser encountered an unexpected error and will close.\n\nDetails were saved to:\n{logPath}",
                    "NegaheNO Web Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
        else
            Debug.WriteLine($"Browser error could not be logged: {logError}\n{exception}");

        Application.Exit();
    }

    internal static void OpenWindow(BrowserProfile profile, bool privateMode = false) =>
        _context?.OpenProfile(profile, privateMode);
}

internal sealed class BrowserApplicationContext : ApplicationContext
{
    private readonly HashSet<Form> _windows = [];

    public BrowserApplicationContext() => Open(new BrowserForm());

    public void OpenProfile(BrowserProfile profile, bool privateMode)
    {
        if (!privateMode)
        {
            var existing = _windows.OfType<BrowserForm>()
                .FirstOrDefault(window => !window.IsPrivateWindow && window.ProfileId == profile.Id);
            if (existing is not null)
            {
                if (existing.WindowState == FormWindowState.Minimized)
                    existing.WindowState = FormWindowState.Normal;
                existing.Activate();
                return;
            }
        }
        Open(new BrowserForm(profile, privateMode));
    }

    public void Open(Form form)
    {
        _windows.Add(form);
        form.FormClosed += (_, _) =>
        {
            _windows.Remove(form);
            if (_windows.Count == 0)
                ExitThread();
        };
        form.Show();
    }
}

internal sealed class BrowserForm : Form
{
    private static readonly Color WindowColor = Color.FromArgb(239, 238, 246);
    private static readonly Color TabStripColor = Color.FromArgb(226, 224, 238);
    private static readonly Color SurfaceColor = Color.White;
    private static readonly Color HoverColor = Color.FromArgb(222, 219, 237);
    private static readonly Color TextColor = Color.FromArgb(40, 37, 57);
    private static readonly Color MutedColor = Color.FromArgb(106, 102, 125);
    private static readonly Color AccentColor = Color.FromArgb(111, 76, 195);
    private static readonly string RootDataFolder = ResolveDataRootFolder();
    private static readonly BrowserProfileRegistry ProfileRegistry = new(RootDataFolder);
    internal static string DataRootFolder => RootDataFolder;
    private static readonly string LogoDataUri = "data:image/jpeg;base64," +
        Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "negahe-no-logo.jpg")));

    private readonly BrowserProfile _profile;
    private readonly bool _isPrivate;
    private readonly string _dataFolder;
    private readonly string _dataFile;
    private readonly string _downloadsFolder;
    private readonly BrowserTabSessionStore _sessionStore;
    private readonly FlowLayoutPanel _tabs = new();
    private readonly FlowLayoutPanel _bookmarkBar = new();
    private readonly Panel _views = new();
    private readonly TextBox _address = new();
    private readonly Button _backButton;
    private readonly Button _forwardButton;
    private readonly Button _bookmarkButton;
    private readonly Button _applicationMenuButton;
    private readonly List<BrowserTab> _browserTabs = [];
    private readonly ToolTip _toolTip = new();
    private Task<CoreWebView2Environment>? _environmentTask;
    private BrowserData _data;
    private PasswordVault _passwordVault;
    private GoogleAccountClient _googleAccount;
    private GoogleDriveSync _driveSync;
    private Panel? _libraryPanel;
    private BrowserTab? _activeTab;
    private bool _restoringTabs;
    private bool _googleOperationInProgress;
    private Button? _securityButton;

    private static string ResolveDataRootFolder()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installedMarker = Path.Combine(AppContext.BaseDirectory, "installed-profile-root.txt");
        return ResolveDataRootFolder(localAppData, File.Exists(installedMarker));
    }

    internal static string ResolveDataRootFolder(string localAppData, bool installedBuild)
    {
        var applicationDataRoot = Path.Combine(localAppData, "NegaheNO Web Browser");
        return installedBuild ? Path.Combine(applicationDataRoot, "InstalledV3") : applicationDataRoot;
    }

    internal static bool ShouldShowLoadingIndicator(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https";

    public BrowserForm() : this(ProfileRegistry.Default)
    {
    }

    internal string ProfileId => _profile.Id;
    internal bool IsPrivateWindow => _isPrivate;

    internal BrowserForm(BrowserProfile profile, bool privateMode = false)
    {
        _profile = profile;
        _isPrivate = privateMode;
        _dataFolder = profile.DataFolder;
        _dataFile = profile.BrowserDataFile;
        _downloadsFolder = Path.Combine(_dataFolder, "Downloads");
        _sessionStore = new BrowserTabSessionStore(profile.SessionFile);
        Directory.CreateDirectory(_dataFolder);
        _data = LoadData(_dataFile);
        _passwordVault = new PasswordVault(profile.PasswordVaultFile);
        _googleAccount = new GoogleAccountClient(_dataFolder);
        _driveSync = new GoogleDriveSync(_googleAccount, profile.Id);

        Text = privateMode
            ? "Private window — NegaheNO Web Browser"
            : $"{profile.Name} — NegaheNO Web Browser";
        MinimumSize = new Size(920, 600);
        Size = new Size(1280, 800);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        BackColor = WindowColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 9F);
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "negahe-no.ico"));

        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = privateMode ? 138 : 116,
            ColumnCount = 1,
            RowCount = privateMode ? 4 : 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = WindowColor
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        if (privateMode)
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

        _tabs.Dock = DockStyle.Fill;
        _tabs.Margin = Padding.Empty;
        _tabs.WrapContents = false;
        _tabs.AutoScroll = true;
        _tabs.Padding = new Padding(8, 5, 8, 0);
        _tabs.BackColor = TabStripColor;
        top.Controls.Add(_tabs, 0, 0);

        var row = 1;
        if (privateMode)
        {
            var privateNotice = new Label
            {
                Text = "Private window · this temporary profile is removed when the window closes",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(245, 237, 255),
                ForeColor = AccentColor
            };
            top.Controls.Add(privateNotice, 0, row++);
        }

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(10, 4, 10, 4),
            BackColor = WindowColor
        };
        _backButton = AddToolbarButton(toolbar, "←", "Back", () => NavigateCommand(tab => tab.View?.CoreWebView2?.GoBack()));
        _forwardButton = AddToolbarButton(toolbar, "→", "Forward", () => NavigateCommand(tab => tab.View?.CoreWebView2?.GoForward()));
        AddToolbarButton(toolbar, "↻", "Reload", () => NavigateCommand(tab => tab.View?.CoreWebView2?.Reload()));

        _address.BorderStyle = BorderStyle.None;
        _address.BackColor = SurfaceColor;
        _address.ForeColor = TextColor;
        _address.Font = new Font("Segoe UI", 10F);
        _address.PlaceholderText = "Search Google or enter address";
        _address.Width = 600;
        _address.Height = 30;
        _address.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _address.Margin = new Padding(10, 4, 8, 3);
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                NavigateAddress(_address.Text, fromAddressBar: true);
                e.SuppressKeyPress = true;
            }
        };
        toolbar.Controls.Add(_address);
        _securityButton = AddToolbarButton(toolbar, "●", "Connection security and site permissions", ShowSitePermissions);
        _bookmarkButton = AddToolbarButton(toolbar, "☆", "Bookmark this page", ToggleBookmark);
        _applicationMenuButton = AddToolbarButton(toolbar, "☰", "Open browser menu", ShowApplicationMenu);
        _applicationMenuButton.Font = new Font("Segoe UI", 12F, FontStyle.Bold);
        _applicationMenuButton.ForeColor = AccentColor;
        toolbar.Resize += (_, _) => ResizeAddressBar(toolbar);
        top.Controls.Add(toolbar, 0, row++);

        _bookmarkBar.Dock = DockStyle.Fill;
        _bookmarkBar.Margin = Padding.Empty;
        _bookmarkBar.WrapContents = false;
        _bookmarkBar.AutoScroll = true;
        _bookmarkBar.Padding = new Padding(12, 1, 0, 2);
        _bookmarkBar.BackColor = SurfaceColor;
        _bookmarkBar.Visible = _data.Settings.ShowBookmarksBar;
        top.Controls.Add(_bookmarkBar, 0, row);
        _views.Dock = DockStyle.Fill;
        _views.BackColor = WindowColor;
        Controls.Add(_views);
        Controls.Add(top);
        ResizeAddressBar(toolbar);

        var newTabButton = AddToolbarButton(_tabs, "+", "New tab", () => AddTab());
        newTabButton.Margin = new Padding(5, 1, 2, 1);
        RebuildBookmarkBar();
        Shown += (_, _) => RestoreTabs();
        FormClosing += (_, _) => SaveSession();
        FormClosed += (_, _) =>
        {
            _toolTip.Dispose();
            foreach (var tab in _browserTabs)
                tab.DisposeLoadingIndicator();
        };
        if (privateMode)
            FormClosed += (_, _) => CleanupPrivateProfile();
    }

    private Button AddToolbarButton(Control parent, string text, string tooltip, Action action)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = parent.BackColor,
            ForeColor = TextColor,
            Font = new Font("Segoe UI", 9F),
            Cursor = Cursors.Hand,
            Margin = new Padding(2, 1, 2, 1),
            Padding = new Padding(7, 0, 7, 0)
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = HoverColor;
        button.Resize += (_, _) => SetRoundedRegion(button, 10);
        button.Click += (_, _) => action();
        _toolTip.SetToolTip(button, tooltip);
        parent.Controls.Add(button);
        return button;
    }

    private void ResizeAddressBar(FlowLayoutPanel toolbar)
    {
        var fixedWidth = toolbar.Controls.Cast<Control>()
            .Where(control => control != _address)
            .Sum(control => control.Width + control.Margin.Horizontal);
        var availableWidth = toolbar.ClientSize.Width - toolbar.Padding.Horizontal
            - fixedWidth - _address.Margin.Horizontal;
        _address.Width = Math.Max(120, availableWidth);
        SetRoundedRegion(_address, 15);
    }

    private void ShowApplicationMenu()
    {
        var menu = new ContextMenuStrip
        {
            BackColor = SurfaceColor,
            ForeColor = TextColor,
            ShowImageMargin = false,
            Padding = new Padding(6),
            Renderer = new ToolStripProfessionalRenderer(new BrowserMenuColorTable())
        };
        DisposeContextMenuWhenClosed(menu);
        menu.Items.Add("New tab", null, (_, _) => AddTab());
        menu.Items.Add("New private window", null, (_, _) => OpenPrivateWindow());
        menu.Items.Add("Profiles", null, (_, _) => ShowProfiles());
        menu.Items.Add("Search open tabs", null, (_, _) => SearchOpenTabs());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Bookmarks", null, (_, _) => ShowLibrary(LibraryKind.Bookmarks));
        menu.Items.Add(_data.Settings.ShowBookmarksBar ? "Hide bookmarks toolbar" : "Show bookmarks toolbar",
            null, (_, _) =>
            {
                _data.Settings.ShowBookmarksBar = !_data.Settings.ShowBookmarksBar;
                _bookmarkBar.Visible = _data.Settings.ShowBookmarksBar;
                SaveData();
            });
        menu.Items.Add("History", null, (_, _) => ShowLibrary(LibraryKind.History));
        menu.Items.Add("Downloads", null, (_, _) => ShowLibrary(LibraryKind.Downloads));
        menu.Items.Add("Saved passwords", null, (_, _) => ShowLibrary(LibraryKind.Passwords));
        menu.Items.Add("Site permissions", null, (_, _) => ShowSitePermissions());
        menu.Items.Add("Clear recent data", null, async (_, _) => await ClearRecentDataAsync());
        menu.Items.Add("Save page for offline reading", null, (_, _) => SaveOfflinePage());
        menu.Items.Add("Reader view", null, async (_, _) => await OpenReaderViewAsync());
        menu.Items.Add("Capture visible page area", null, async (_, _) => await CapturePageAsync());
        menu.Items.Add("Copy page text", null, async (_, _) => await CopyPageTextAsync());
        menu.Items.Add("Translate page", null, (_, _) => TranslatePage());
        menu.Items.Add("Picture-in-picture", null, async (_, _) => await EnablePictureInPictureAsync());
        menu.Items.Add("Print / save page as PDF", null, async (_, _) => await PrintPageToPdfAsync());
        menu.Items.Add("Manage PDFs", null, (_, _) => ShowLibrary(LibraryKind.Pdfs));
        menu.Items.Add("Backup bookmarks & settings", null, (_, _) => ExportBrowserBackup());
        menu.Items.Add("Restore bookmarks & settings", null, (_, _) => ImportBrowserBackup());
        menu.Items.Add(new ToolStripSeparator());
        if (!_isPrivate)
            menu.Items.Add("Google account", null, (_, _) => ShowLibrary(LibraryKind.Google));
        menu.Items.Add("Settings", null, (_, _) => ShowSettingsDialog());
        menu.Items.Add("About & updates", null, (_, _) => ShowAboutDialog());
        menu.Show(_applicationMenuButton, new Point(_applicationMenuButton.Width - menu.PreferredSize.Width, _applicationMenuButton.Height));
    }

    private void ShowProfiles()
    {
        using var dialog = new Form
        {
            Text = "Browser profiles",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(390, 180),
            BackColor = WindowColor,
            ForeColor = TextColor,
            Font = Font
        };
        var picker = new ComboBox
        {
            Location = new Point(18, 30),
            Width = 350,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = SurfaceColor,
            ForeColor = TextColor
        };
        var profiles = ProfileRegistry.Profiles;
        picker.Items.AddRange(profiles.Cast<object>().ToArray());
        picker.DisplayMember = nameof(BrowserProfile.Name);
        picker.SelectedItem = profiles.FirstOrDefault(item => item.Id == _profile.Id);
        var open = new Button
        {
            Text = "Open profile",
            Location = new Point(18, 76),
            Size = new Size(110, 32),
            BackColor = AccentColor,
            ForeColor = Color.White
        };
        var create = new Button
        {
            Text = "Create profile",
            Location = new Point(138, 76),
            Size = new Size(110, 32)
        };
        var close = new Button
        {
            Text = "Close",
            DialogResult = DialogResult.Cancel,
            Location = new Point(268, 76),
            Size = new Size(100, 32)
        };
        open.Click += (_, _) =>
        {
            if (picker.SelectedItem is BrowserProfile selected)
                Program.OpenWindow(selected);
            dialog.Close();
        };
        create.Click += (_, _) =>
        {
            var name = PromptForText("Create profile", "Profile name:");
            if (string.IsNullOrWhiteSpace(name))
                return;
            try
            {
                var profile = ProfileRegistry.Create(name);
                Program.OpenWindow(profile);
                dialog.Close();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        dialog.Controls.AddRange([picker, open, create, close]);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private void OpenPrivateWindow() => Program.OpenWindow(BrowserProfile.Private(), privateMode: true);

    private void RestoreTabs()
    {
        if (_restoringTabs)
            return;

        _restoringTabs = true;
        try
        {
            var session = _isPrivate ? new BrowserWindowSession() : _sessionStore.Load();
            if (session.Tabs.Count == 0)
            {
                if (!_isPrivate && _data.Settings.StartupUrls.Count > 0)
                {
                    foreach (var address in _data.Settings.StartupUrls)
                        AddTab(address);
                }
                else
                    AddTab();
            }
            else
            {
                for (var index = 0; index < session.Tabs.Count; index++)
                {
                    var state = session.Tabs[index];
                    var tab = AddTab(string.IsNullOrEmpty(state.Address) ? null : state.Address);
                    tab.IsPinned = state.IsPinned;
                    tab.Group = state.Group;
                    UpdateTabTitle(tab);
                    if (index == session.ActiveTabIndex)
                        ActivateTab(tab);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Open tabs could not be restored.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            AddTab();
        }
        finally
        {
            _restoringTabs = false;
        }
        ReorderTabs();
        SaveSession();
    }

    private void SaveSession()
    {
        if (_isPrivate || _restoringTabs || IsDisposed || _browserTabs.Count == 0)
            return;
        try
        {
            _sessionStore.Save(new BrowserWindowSession
            {
                ActiveTabIndex = Math.Max(0, _browserTabs.IndexOf(_activeTab!)),
                Tabs = _browserTabs.Select(tab => new BrowserTabSession
                {
                    Address = GetRestorableAddress(tab.View.CoreWebView2?.Source) is { Length: > 0 } source
                        ? source
                        : tab.LastKnownAddress,
                    IsPinned = tab.IsPinned,
                    Group = tab.Group
                }).ToList()
            });
        }

        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Open tabs could not be saved.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string GetRestorableAddress(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsoluteUri
            : "";

    private void ShowTabMenu(BrowserTab tab)
    {
        var menu = new ContextMenuStrip();
        DisposeContextMenuWhenClosed(menu);
        menu.Items.Add(tab.IsPinned ? "Unpin tab" : "Pin tab", null, (_, _) =>
        {
            tab.IsPinned = !tab.IsPinned;
            UpdateTabTitle(tab);
            ReorderTabs();
            SaveSession();
        });
        var groups = new ToolStripMenuItem("Move to group");
        foreach (var group in new[] { "Work", "Personal", "Research", "Clear group" })
        {
            groups.DropDownItems.Add(group, null, (_, _) =>
            {
                tab.Group = group == "Clear group" ? null : group;
                UpdateTabTitle(tab);
                SaveSession();
            });
        }
        menu.Items.Add(groups);
        menu.Items.Add("Close tab", null, (_, _) => CloseTab(tab));
        menu.Show(Cursor.Position);
    }

    private void DisposeContextMenuWhenClosed(ContextMenuStrip menu)
    {
        menu.Closed += (_, _) =>
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(new Action(menu.Dispose));
            else
                menu.Dispose();
        };
    }

    private void ReorderTabs()
    {
        var ordered = _browserTabs.OrderByDescending(tab => tab.IsPinned).ToArray();
        for (var index = 0; index < ordered.Length; index++)
            _tabs.Controls.SetChildIndex(ordered[index].TabButton, index + 1);
        _browserTabs.Clear();
        _browserTabs.AddRange(ordered);
    }

    private void SearchOpenTabs()
    {
        using var dialog = new Form
        {
            Text = "Search open tabs",
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(520, 380),
            MinimumSize = new Size(400, 280),
            BackColor = SurfaceColor,
            Font = Font
        };
        var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Search titles, URLs, or groups" };
        var results = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        var matchingTabs = new List<BrowserTab>();
        void RefreshResults()
        {
            matchingTabs = _browserTabs.Where(tab =>
            {
                var query = search.Text.Trim();
                return query.Length == 0 || tab.TabButton.AccessibleName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                    || tab.View.CoreWebView2?.Source.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                    || tab.Group?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            }).ToList();
            results.Items.Clear();
            foreach (var tab in matchingTabs)
                results.Items.Add($"{(tab.IsPinned ? "📌 " : "")}{(tab.Group is null ? "" : $"[{tab.Group}] ")}{tab.TabButton.AccessibleName ?? tab.View.CoreWebView2?.Source ?? "New tab"}");
        }
        search.TextChanged += (_, _) => RefreshResults();
        results.DoubleClick += (_, _) =>
        {
            if (results.SelectedIndex >= 0)
            {
                ActivateTab(matchingTabs[results.SelectedIndex]);
                dialog.Close();
            }
        };
        dialog.Controls.Add(results);
        dialog.Controls.Add(search);
        RefreshResults();
        dialog.Shown += (_, _) => search.Focus();
        dialog.ShowDialog(this);
    }

    private static string? PromptForText(string title, string prompt)
    {
        using var dialog = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(380, 125)
        };
        var label = new Label { Text = prompt, Location = new Point(16, 14), AutoSize = true };
        var input = new TextBox { Location = new Point(16, 38), Width = 345 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(200, 78), Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(286, 78), Width = 75 };
        dialog.Controls.AddRange([label, input, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog() == DialogResult.OK ? input.Text : null;
    }

    private static void SetRoundedRegion(Control control, int radius)
    {
        if (control.Width < 2 || control.Height < 2)
            return;

        var diameter = Math.Min(radius * 2, Math.Min(control.Width, control.Height));
        var bounds = new Rectangle(0, 0, control.Width, control.Height);
        using var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        var previous = control.Region;
        control.Region = new Region(path);
        previous?.Dispose();
    }

    private BrowserTab AddTab(string? address = null)
    {
        var page = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = WindowColor };
        var browser = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        page.Controls.Add(browser);

        var loadingOverlay = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = false };
        var loadingLogo = new FadingLogoPictureBox
        {
            Image = Image.FromFile(Path.Combine(AppContext.BaseDirectory, "Assets", "negahe-no-logo.jpg")),
            BackColor = Color.White,
            AccessibleName = "NegaheNO Web Browser loading logo"
        };
        var loadingText = new Label
        {
            Text = "در حال بارگذاری...",
            AutoSize = true,
            ForeColor = AccentColor,
            Font = new Font("Segoe UI", 12F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter
        };
        loadingOverlay.Controls.Add(loadingLogo);
        loadingOverlay.Controls.Add(loadingText);
        loadingOverlay.Resize += (_, _) => LayoutLoadingIndicator(loadingOverlay, loadingLogo, loadingText);
        page.Controls.Add(loadingOverlay);
        LayoutLoadingIndicator(loadingOverlay, loadingLogo, loadingText);
        _views.Controls.Add(page);

        var tabButton = new Button
        {
            Text = "New tab  ×",
            Width = 185,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = TabStripColor,
            ForeColor = TextColor,
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 1, 3, 1),
            Padding = new Padding(10, 0, 10, 0)
        };
        tabButton.FlatAppearance.BorderSize = 0;
        tabButton.FlatAppearance.MouseOverBackColor = SurfaceColor;
        tabButton.Resize += (_, _) => SetRoundedRegion(tabButton, 11);
        _tabs.Controls.Add(tabButton);
        var loadingTimer = new System.Windows.Forms.Timer { Interval = 40 };
        var tab = new BrowserTab(page, browser, tabButton, loadingOverlay, loadingLogo, loadingText, loadingTimer);
        loadingTimer.Tick += (_, _) => tab.AdvanceLoadingAnimation();
        tab.LastKnownAddress = address ?? "";
        _browserTabs.Add(tab);
        tab.TabButton.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Middle)
            {
                if (!tab.IsPinned)
                    CloseTab(tab);
            }
            else if (e.Button == MouseButtons.Right)
                ShowTabMenu(tab);
            else if (e.Button == MouseButtons.Left && !tab.IsPinned && e.X >= tab.TabButton.Width - 26)
                CloseTab(tab);
            else if (e.Button == MouseButtons.Left)
                ActivateTab(tab);
        };
        tab.View.DefaultBackgroundColor = Color.White;
        ActivateTab(tab);
        _ = InitializeTabAsync(tab, address);
        return tab;
    }

    private static void LayoutLoadingIndicator(Panel overlay, PictureBox logo, Label text)
    {
        var width = Math.Max(1, Math.Min(420, overlay.ClientSize.Width - 48));
        var height = (int)(width * 2.0 / 3.0);
        var totalHeight = height + text.Height + 16;
        var top = Math.Max(0, (overlay.ClientSize.Height - totalHeight) / 2);
        logo.SetBounds((overlay.ClientSize.Width - width) / 2, top, width, height);
        text.Location = new Point(
            (overlay.ClientSize.Width - text.Width) / 2,
            top + height + 12);
    }

    private async Task InitializeTabAsync(BrowserTab tab, string? address)
    {
        try
        {
            await tab.View.EnsureCoreWebView2Async(await GetEnvironmentAsync());
            if (IsDisposed || tab.Page.IsDisposed)
                return;

            var core = tab.View.CoreWebView2;
            Directory.CreateDirectory(_downloadsFolder);
            core.Profile.DefaultDownloadFolderPath = _downloadsFolder;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = true;
            core.NavigationStarting += (_, e) =>
            {
                if (tab.ShouldShowLoadingIndicator(e.Uri))
                    tab.ShowLoadingIndicator();
                else
                    tab.HideLoadingIndicator();
            };
            core.PermissionRequested += (_, e) => HandlePermissionRequest(tab, e);
            core.DocumentTitleChanged += (_, _) => UpdateTabTitle(tab);
            core.SourceChanged += (_, _) =>
            {
                if (_activeTab == tab)
                {
                    UpdateAddressBar();
                    UpdateBookmarkButton();
                    UpdateSecurityButton();
                }
                tab.LastKnownAddress = GetRestorableAddress(core.Source);
                SaveSession();
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess && Uri.TryCreate(core.Source, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https")
                {
                    if (!_isPrivate)
                    {
                        _data.History.Insert(0, new HistoryEntry(core.Source, core.DocumentTitle, DateTimeOffset.UtcNow));
                        SaveData();
                    }
                }

                ApplyAccessibilitySettings(tab);
                SaveSession();
                if (_activeTab == tab)
                    UpdateNavigationButtons();
                tab.CompleteLoadingNavigation();
                tab.HideLoadingIndicator();
            };
            core.ProcessFailed += (_, _) =>
            {
                tab.CompleteLoadingNavigation();
                tab.HideLoadingIndicator();
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                AddTab(e.Uri);
            };
            core.WebMessageReceived += (_, e) =>
            {
                var message = e.TryGetWebMessageAsString();
                if (message.StartsWith("search:", StringComparison.Ordinal))
                    NavigateAddress(Uri.UnescapeDataString(message["search:".Length..]));
                else if (message.StartsWith("pip-error:", StringComparison.Ordinal))
                    MessageBox.Show(this, Uri.UnescapeDataString(message["pip-error:".Length..]),
                        "Picture-in-picture", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            core.DownloadStarting += (_, e) => TrackDownload(e);

            if (!string.IsNullOrWhiteSpace(address))
                NavigateTab(tab, address);
            else if (!string.IsNullOrWhiteSpace(_data.Settings.HomePageUrl)
                && Uri.TryCreate(_data.Settings.HomePageUrl, UriKind.Absolute, out var homeUri)
                && homeUri.Scheme is "http" or "https")
                core.Navigate(homeUri.AbsoluteUri);
            else
                core.NavigateToString(HomePage);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"WebView2 could not be initialized.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Task<CoreWebView2Environment> GetEnvironmentAsync() =>
        _environmentTask ??= CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: _profile.WebViewDataFolder,
            options: null);

                private void HandlePermissionRequest(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs args)
                {
                    if (args.PermissionKind is not (CoreWebView2PermissionKind.Camera
                        or CoreWebView2PermissionKind.Microphone
                        or CoreWebView2PermissionKind.Geolocation
                        or CoreWebView2PermissionKind.Notifications))
                        return;

                    if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var requestingUri)
                        || requestingUri.Scheme is not ("http" or "https"))
                    {
                        args.State = CoreWebView2PermissionState.Deny;
                        args.Handled = true;
                        return;
                    }
                    args.SavesInProfile = false;

                    var origin = requestingUri.GetLeftPart(UriPartial.Authority);
                    var setting = _data.SitePermissions.FirstOrDefault(item =>
                        item.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase)
                        && item.Permission == args.PermissionKind.ToString());
                    bool allowed;
                    if (setting is null)
                    {
                        var result = MessageBox.Show(this,
                            $"{origin} is requesting {PermissionLabel(args.PermissionKind)}.\n\nAllow this site?",
                            "Site permission", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2);
                        allowed = result == DialogResult.Yes;
                        if (result != DialogResult.Cancel)
                        {
                            _data.SitePermissions.RemoveAll(item =>
                                item.Origin.Equals(origin, StringComparison.OrdinalIgnoreCase)
                                && item.Permission == args.PermissionKind.ToString());
                            _data.SitePermissions.Add(new SitePermissionSetting(origin,
                                args.PermissionKind.ToString(), allowed));
                            SaveData();
                        }
                    }
                    else
                        allowed = setting.Allowed;

                    args.State = allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                    args.Handled = true;
                }

                private static string PermissionLabel(CoreWebView2PermissionKind kind) => kind switch
                {
                    CoreWebView2PermissionKind.Camera => "camera access",
                    CoreWebView2PermissionKind.Microphone => "microphone access",
                    CoreWebView2PermissionKind.Geolocation => "your location",
                    CoreWebView2PermissionKind.Notifications => "notifications",
                    _ => kind.ToString()
                };

                private void UpdateSecurityButton()
                {
                    if (_securityButton is null)
                        return;
                    var source = _activeTab?.View.CoreWebView2?.Source;
                    var isSecure = Uri.TryCreate(source, UriKind.Absolute, out var uri)
                        && uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
                    _securityButton.Text = isSecure ? "🔒" : "ⓘ";
                    _securityButton.ForeColor = isSecure ? AccentColor : Color.DarkGoldenrod;
                    _securityButton.AccessibleName = isSecure
                        ? "HTTPS connection; click to manage site permissions"
                        : "Connection is not confirmed secure; click to manage site permissions";
                }

                private async Task EnablePictureInPictureAsync()
                {
                    if (_activeTab?.View.CoreWebView2 is not { } core)
                        return;
                    const string script = """
                        (() => {
                          if (!document.pictureInPictureEnabled) return false;
                          let button = document.getElementById('__negahe_pip_button');
                          if (button) button.remove();
                          button = document.createElement('button');
                          button.id = '__negahe_pip_button';
                          button.textContent = 'Start picture-in-picture';
                          Object.assign(button.style, {
                            position:'fixed',right:'18px',bottom:'18px',zIndex:'2147483647',
                            padding:'10px 14px',border:'0',borderRadius:'18px',
                            background:'#6f4cc3',color:'white',font:'14px Segoe UI,sans-serif',
                            boxShadow:'0 2px 12px #0005',cursor:'pointer'
                          });
                          button.onclick = async () => {
                            const video = [...document.querySelectorAll('video')]
                              .sort((a,b)=>(b.videoWidth*b.videoHeight)-(a.videoWidth*a.videoHeight))[0];
                            try {
                              if (!video || !video.requestPictureInPicture)
                                throw new Error('No Picture-in-Picture capable video was found.');
                              await video.requestPictureInPicture();
                            } catch (error) {
                              window.chrome.webview.postMessage('pip-error:' + encodeURIComponent(error.message));
                            }
                          };
                          document.documentElement.appendChild(button);
                          return true;
                        })()
                        """;
                    try
                    {
                        var result = await core.ExecuteScriptAsync(script);
                        if (result != "true")
                            MessageBox.Show(this, "This page does not support Picture-in-Picture. For supported pages, click the in-page button that was added.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException)
                    {
                        MessageBox.Show(this, $"Picture-in-Picture control could not be added.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }

                private async Task PrintPageToPdfAsync()
                {
                    var core = _activeTab?.View.CoreWebView2;
                    if (core is null)
                        return;
                    using var dialog = new SaveFileDialog
                    {
                        Title = "Save page as PDF",
                        Filter = "PDF document (*.pdf)|*.pdf",
                        FileName = "web-page.pdf",
                        AddExtension = true
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    try
                    {
                        var saved = await core.PrintToPdfAsync(dialog.FileName);
                        if (!saved)
                            MessageBox.Show(this, "WebView2 could not create the PDF for this page.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        else
                            MessageBox.Show(this, "PDF saved. PDF documents can be opened in WebView2 or your configured PDF app. Embedded PDF annotation is not available in this app.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException)
                    {
                        MessageBox.Show(this, $"PDF could not be saved.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private void ExportBrowserBackup()
                {
                    using var dialog = new SaveFileDialog
                    {
                        Title = "Back up bookmarks and settings",
                        Filter = "NegaheNO backup (*.json)|*.json",
                        FileName = "negahe-browser-backup.json",
                        AddExtension = true
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    try
                    {
                        var backup = new BrowserBackupPayload
                        {
                            Bookmarks = _data.Bookmarks.ToList(),
                            Settings = _data.Settings
                        };
                        File.WriteAllText(dialog.FileName,
                            JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
                        MessageBox.Show(this, "Bookmarks and settings were backed up. History, downloads, passwords, site permissions, and Google credentials are not included.",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        MessageBox.Show(this, $"Backup could not be written.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private void ImportBrowserBackup()
                {
                    using var dialog = new OpenFileDialog
                    {
                        Title = "Restore bookmarks and settings",
                        Filter = "NegaheNO backup (*.json)|*.json",
                        CheckFileExists = true,
                        Multiselect = false
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    try
                    {
                        var backup = JsonSerializer.Deserialize<BrowserBackupPayload>(File.ReadAllText(dialog.FileName))
                            ?? throw new InvalidDataException("This backup file is empty or invalid.");
                        backup.Bookmarks ??= [];
                        backup.Settings ??= new BrowserSettings();
                        if (backup.Version != 1)
                            throw new InvalidDataException("This backup version is not supported.");
                        if (backup.Bookmarks.Any(item => item is null || !Uri.TryCreate(item.Url, UriKind.Absolute, out var uri)
                            || uri.Scheme is not ("http" or "https")))
                            throw new InvalidDataException("The backup contains an invalid bookmark URL.");
                        if (MessageBox.Show(this,
                            $"Restore {backup.Bookmarks.Count} bookmark(s) and replace browser settings? Passwords and Google account data are not included.",
                            "Restore backup", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                            return;

                        var known = new HashSet<string>(_data.Bookmarks.Select(item => item.Url), BrowserUrlComparer.Instance);
                        foreach (var bookmark in backup.Bookmarks.Where(item => known.Add(item.Url)))
                        {
                            _data.DeletedBookmarks.RemoveAll(item =>
                                BrowserUrlComparer.Instance.Equals(item.Url, bookmark.Url));
                            _data.Bookmarks.Add(bookmark);
                        }
                        _data.Settings.UpdatedAt = DateTimeOffset.UtcNow;
                        ValidateSettings(backup.Settings);
                        _data.Settings = backup.Settings;
                        SaveData();
                        RebuildBookmarkBar();
                        _bookmarkBar.Visible = _data.Settings.ShowBookmarksBar;
                        ShowLibrary(LibraryKind.Bookmarks);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
                    {
                        MessageBox.Show(this, $"Backup could not be restored.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private void ShowSitePermissions()
                {
                    ShowLibrary(LibraryKind.SitePermissions);
                }

                private async Task ClearRecentDataAsync()
                {
                    if (_activeTab?.View.CoreWebView2 is not { } core)
                        return;

                    using var dialog = new Form
                    {
                        Text = "Clear recent browsing data",
                        FormBorderStyle = FormBorderStyle.FixedDialog,
                        StartPosition = FormStartPosition.CenterParent,
                        MinimizeBox = false,
                        MaximizeBox = false,
                        ClientSize = new Size(390, 170),
                        BackColor = WindowColor,
                        Font = Font
                    };
                    var period = new ComboBox
                    {
                        Location = new Point(18, 30),
                        Width = 350,
                        DropDownStyle = ComboBoxStyle.DropDownList
                    };
                    period.Items.AddRange(["Last hour", "Last 24 hours", "Last 7 days", "All time"]);
                    period.SelectedIndex = 3;
                    var note = new Label
                    {
                        Text = "Clears cookies, site storage, cache, browser history and download records. Downloaded files remain on disk.",
                        Location = new Point(18, 68),
                        Size = new Size(350, 42),
                        ForeColor = MutedColor
                    };
                    var clear = new Button
                    {
                        Text = "Clear data",
                        Location = new Point(208, 122),
                        Size = new Size(90, 30),
                        BackColor = AccentColor,
                        ForeColor = Color.White
                    };
                    var cancel = new Button
                    {
                        Text = "Cancel",
                        DialogResult = DialogResult.Cancel,
                        Location = new Point(308, 122),
                        Size = new Size(70, 30)
                    };
                    dialog.Controls.AddRange([period, note, clear, cancel]);
                    dialog.CancelButton = cancel;
                    var selectedPeriod = -1;
                    clear.Click += (_, _) =>
                    {
                        selectedPeriod = period.SelectedIndex;
                        dialog.Close();
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK && selectedPeriod < 0)
                        return;

                    try
                    {
                        var now = DateTime.Now;
                        var from = GetClearBrowsingDataStartTime(selectedPeriod, now);
                        const CoreWebView2BrowsingDataKinds kinds = CoreWebView2BrowsingDataKinds.AllSite
                            | CoreWebView2BrowsingDataKinds.DiskCache
                            | CoreWebView2BrowsingDataKinds.BrowsingHistory
                            | CoreWebView2BrowsingDataKinds.DownloadHistory;
                        if (from is { } startTime)
                            await core.Profile.ClearBrowsingDataAsync(kinds, startTime, now);
                        else
                            await core.Profile.ClearBrowsingDataAsync(kinds);
                        var cutoff = from is { } start ? new DateTimeOffset(start) : DateTimeOffset.MinValue;
                        var cleared = _data.History.Where(item => item.VisitedAt >= cutoff).ToList();
                        if (from is null)
                        {
                            _data.HistoryClearedAt = DateTimeOffset.UtcNow;
                            _data.DeletedHistoryEntries.Clear();
                        }
                        else
                            _data.DeletedHistoryEntries.AddRange(cleared);
                        _data.History.RemoveAll(item => item.VisitedAt >= cutoff);
                        _data.Downloads.RemoveAll(item => item.State != "In progress"
                            && (selectedPeriod == 3 || item.StartedAt >= cutoff));
                        SaveData();
                        MessageBox.Show(this, "Recent browsing data was cleared. Downloaded files were not deleted.",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException
                        or ArgumentOutOfRangeException)
                    {
                        MessageBox.Show(this, $"Browsing data could not be cleared.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                internal static DateTime? GetClearBrowsingDataStartTime(int selectedPeriod, DateTime now) =>
                    selectedPeriod switch
                    {
                        0 => now.AddHours(-1),
                        1 => now.AddDays(-1),
                        2 => now.AddDays(-7),
                        3 => null,
                        _ => throw new ArgumentOutOfRangeException(nameof(selectedPeriod))
                    };

                private void ApplyAccessibilitySettings(BrowserTab tab)
                {
                    if (tab.View.CoreWebView2 is not { } core)
                        return;
                    var zoom = Math.Clamp(_data.Settings.DefaultZoomPercent, 50, 200);
                    var fontSize = Math.Clamp(_data.Settings.DefaultFontSize, 0, 40);
                    var script = $"document.documentElement.style.zoom='{zoom}%';" +
                        (fontSize > 0
                            ? $"document.documentElement.style.setProperty('font-size','{fontSize}px','important');"
                            : "document.documentElement.style.removeProperty('font-size');");
                    _ = core.ExecuteScriptAsync(script);
                }

                private async Task CapturePageAsync()
                {
                    var core = _activeTab?.View.CoreWebView2;
                    if (core is null)
                        return;
                    using var dialog = new SaveFileDialog
                    {
                        Title = "Capture page",
                        Filter = "PNG image (*.png)|*.png",
                        FileName = "page-capture.png",
                        AddExtension = true
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    try
                    {
                        await using var stream = File.Create(dialog.FileName);
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
                        MessageBox.Show(this, "Visible page area captured.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException)
                    {
                        MessageBox.Show(this, $"Page capture failed.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private async Task CopyPageTextAsync()
                {
                    var core = _activeTab?.View.CoreWebView2;
                    if (core is null)
                        return;
                    try
                    {
                        var json = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                        var text = JsonSerializer.Deserialize<string>(json) ?? "";
                        if (text.Length == 0)
                        {
                            MessageBox.Show(this, "This page has no readable text to copy.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        Clipboard.SetText(text);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException or ExternalException)
                    {
                        MessageBox.Show(this, $"Page text could not be copied.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private async Task OpenReaderViewAsync()
                {
                    var core = _activeTab?.View.CoreWebView2;
                    if (core is null)
                        return;
                    try
                    {
                        var json = await core.ExecuteScriptAsync(
                            "JSON.stringify({title:document.title,text:(document.querySelector('article,main')||document.body)?.innerText||''})");
                        var payload = JsonSerializer.Deserialize<string>(json) ?? "{}";
                        using var result = JsonDocument.Parse(payload);
                        var title = WebUtility.HtmlEncode(result.RootElement.GetProperty("title").GetString() ?? "Reader view");
                        var text = WebUtility.HtmlEncode(result.RootElement.GetProperty("text").GetString() ?? "");
                        if (text.Length == 0)
                        {
                            MessageBox.Show(this, "No readable page text was found.",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        var html = $"<!doctype html><meta charset=\"utf-8\"><title>{title}</title>" +
                            "<style>body{max-width:760px;margin:6vh auto;padding:0 24px;color:#29263a;" +
                            "font:20px/1.75 Georgia,serif;white-space:pre-wrap}h1{font:600 32px/1.25 'Segoe UI',sans-serif}</style>" +
                            $"<h1>{title}</h1><article>{text}</article>";
                        var readerTab = AddTab();
                        await readerTab.View.EnsureCoreWebView2Async(await GetEnvironmentAsync());
                        readerTab.View.CoreWebView2.NavigateToString(html);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException or JsonException)
                    {
                        MessageBox.Show(this, $"Reader view could not be created.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private void SaveOfflinePage()
                {
                    var core = _activeTab?.View.CoreWebView2;
                    if (core is null)
                        return;
                    using var dialog = new SaveFileDialog
                    {
                        Title = "Save offline reading copy",
                        Filter = "HTML file (*.html)|*.html",
                        FileName = "offline-page.html",
                        AddExtension = true
                    };
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    _ = SaveOfflinePageAsync(core, dialog.FileName);
                }

                private async Task SaveOfflinePageAsync(CoreWebView2 core, string filePath)
                {
                    try
                    {
                        var json = await core.ExecuteScriptAsync(
                            "JSON.stringify({title:document.title,text:(document.querySelector('article,main')||document.body)?.innerText||'',url:location.href})");
                        var payload = JsonSerializer.Deserialize<string>(json) ?? "{}";
                        using var result = JsonDocument.Parse(payload);
                        var title = WebUtility.HtmlEncode(result.RootElement.GetProperty("title").GetString() ?? "Saved page");
                        var text = WebUtility.HtmlEncode(result.RootElement.GetProperty("text").GetString() ?? "");
                        var url = WebUtility.HtmlEncode(result.RootElement.GetProperty("url").GetString() ?? "");
                        var html = $"<!doctype html><meta charset=\"utf-8\"><title>{title}</title>" +
                            "<style>body{max-width:760px;margin:5vh auto;padding:0 24px;color:#29263a;" +
                            "font:18px/1.7 Georgia,serif;white-space:pre-wrap}small{font:13px 'Segoe UI',sans-serif}</style>" +
                            $"<h1>{title}</h1><small>Saved from {url}</small><article>{text}</article>";
                        await File.WriteAllTextAsync(filePath, html, Encoding.UTF8);
                        MessageBox.Show(this, "A self-contained text reading copy was saved. Original scripts, images, and interactive content are not included.",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException or JsonException)
                    {
                        MessageBox.Show(this, $"Offline reading copy could not be saved.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }

                private void TranslatePage()
                {
                    var source = _activeTab?.View.CoreWebView2?.Source;
                    if (!Uri.TryCreate(source, UriKind.Absolute, out var pageUri)
                        || pageUri.Scheme is not ("http" or "https"))
                        return;
                    using var dialog = new Form
                    {
                        Text = "Translate page",
                        FormBorderStyle = FormBorderStyle.FixedDialog,
                        StartPosition = FormStartPosition.CenterParent,
                        MinimizeBox = false,
                        MaximizeBox = false,
                        ClientSize = new Size(340, 140),
                        Font = Font
                    };
                    var label = new Label
                    {
                        Text = "Google Translate opens this URL in a new tab; the translation service can access the page.",
                        Location = new Point(16, 12),
                        Size = new Size(308, 42)
                    };
                    var language = new ComboBox
                    {
                        Location = new Point(16, 60),
                        Width = 308,
                        DropDownStyle = ComboBoxStyle.DropDownList
                    };
                    language.Items.AddRange(["English (en)", "Persian (fa)", "Spanish (es)", "French (fr)", "German (de)", "Japanese (ja)"]);
                    language.SelectedIndex = 0;
                    var open = new Button { Text = "Translate", Location = new Point(144, 98), Width = 82, DialogResult = DialogResult.OK };
                    var cancel = new Button { Text = "Cancel", Location = new Point(234, 98), Width = 82, DialogResult = DialogResult.Cancel };
                    dialog.Controls.AddRange([label, language, open, cancel]);
                    dialog.AcceptButton = open;
                    dialog.CancelButton = cancel;
                    if (dialog.ShowDialog(this) != DialogResult.OK || language.SelectedItem is not string selected)
                        return;
                    var code = selected[(selected.LastIndexOf('(') + 1)..^1];
                    AddTab($"https://translate.google.com/translate?sl=auto&tl={Uri.EscapeDataString(code)}&u={Uri.EscapeDataString(pageUri.AbsoluteUri)}");
                }

                private void CleanupPrivateProfile()
                {
                    foreach (var tab in _browserTabs)
                        tab.View.Dispose();
                    try
                    {
                        if (Directory.Exists(_dataFolder))
                            Directory.Delete(_dataFolder, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        MessageBox.Show($"Temporary private profile data could not be fully removed.\n\n{ex.Message}",
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }

    private void ActivateTab(BrowserTab tab)
    {
        _activeTab = tab;
        foreach (var item in _browserTabs)
        {
            item.Page.Visible = item == tab;
            item.TabButton.BackColor = item == tab ? SurfaceColor : TabStripColor;
            item.TabButton.ForeColor = item == tab ? TextColor : MutedColor;
        }

        UpdateAddressBar();
        UpdateNavigationButtons();
        UpdateBookmarkButton();
        UpdateSecurityButton();
        SaveSession();
        tab.Page.BringToFront();
    }

    private void CloseTab(BrowserTab tab)
    {
        if (_browserTabs.Count == 1)
        {
            tab.View.CoreWebView2?.NavigateToString(HomePage);
            return;
        }

        var index = _browserTabs.IndexOf(tab);
        _browserTabs.Remove(tab);
        tab.DisposeLoadingIndicator();
        _tabs.Controls.Remove(tab.TabButton);
        _views.Controls.Remove(tab.Page);
        tab.TabButton.Dispose();
        tab.View.Dispose();
        tab.Page.Dispose();
        if (_activeTab == tab)
            ActivateTab(_browserTabs[Math.Max(0, index - 1)]);
        SaveSession();
    }

    private void NavigateAddress(string text, bool fromAddressBar = false)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var input = text.Trim();
        var tab = _activeTab;
        if (tab is null)
            return;

        if (fromAddressBar)
            tab.RequestLoadingIndicator();

        if (Uri.TryCreate(input, UriKind.Absolute, out var absolute)
            && absolute.Scheme is "http" or "https")
            NavigateTab(tab, absolute.AbsoluteUri);
        else if (!input.Contains(' ')
            && (input.Contains('.') || input.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || input.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate("https://" + input, UriKind.Absolute, out var host))
            NavigateTab(tab, host.AbsoluteUri);
        else
        {
            var searchUrl = _data.Settings.SearchEngine switch
            {
                "Bing" => "https://www.bing.com/search?q=",
                "DuckDuckGo" => "https://duckduckgo.com/?q=",
                _ => "https://www.google.com/search?q="
            };
            NavigateTab(tab, searchUrl + Uri.EscapeDataString(input));
        }
    }

    private static void NavigateTab(BrowserTab tab, string address)
    {
        if (tab.View.CoreWebView2 is not null)
            tab.View.CoreWebView2.Navigate(address);
    }

    private void NavigateCommand(Action<BrowserTab> command)
    {
        if (_activeTab is not null)
            command(_activeTab);
    }

    private void UpdateAddressBar()
    {
        var source = _activeTab?.View.CoreWebView2?.Source ?? "";
        _address.Text = source is "about:blank" ? "" : source;
        _address.SelectionStart = 0;
        _address.SelectionLength = 0;
    }

    private void UpdateTabTitle(BrowserTab tab)
    {
        var title = tab.View.CoreWebView2?.DocumentTitle;
        var prefix = (tab.IsPinned ? "Pinned · " : "") + (tab.Group is null ? "" : $"[{tab.Group}] ");
        tab.TabButton.Text = prefix + Truncate(string.IsNullOrWhiteSpace(title) ? "New Tab" : title, 18)
            + (tab.IsPinned ? "" : " ×");
        tab.TabButton.AccessibleName = title;
    }

    private void UpdateNavigationButtons()
    {
        var core = _activeTab?.View.CoreWebView2;
        _backButton.Enabled = core?.CanGoBack ?? false;
        _forwardButton.Enabled = core?.CanGoForward ?? false;
    }

    private void ToggleBookmark()
    {
        var core = _activeTab?.View.CoreWebView2;
        if (core is null || !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return;

        var existing = _data.Bookmarks.FirstOrDefault(item =>
            BrowserUrlComparer.Instance.Equals(item.Url, core.Source));
        if (existing is not null)
        {
            _data.Bookmarks.Remove(existing);
            _data.DeletedBookmarks.RemoveAll(item => BrowserUrlComparer.Instance.Equals(item.Url, existing.Url));
            _data.DeletedBookmarks.Add(new BookmarkTombstone(existing.Url, DateTimeOffset.UtcNow));
        }
        else
        {
            _data.DeletedBookmarks.RemoveAll(item => BrowserUrlComparer.Instance.Equals(item.Url, core.Source));
            _data.Bookmarks.Insert(0, new BookmarkEntry(core.Source,
                string.IsNullOrWhiteSpace(core.DocumentTitle) ? core.Source : core.DocumentTitle));
        }
        SaveData();
        RebuildBookmarkBar();
        UpdateBookmarkButton();
    }

    private void UpdateBookmarkButton()
    {
        var source = _activeTab?.View.CoreWebView2?.Source;
        _bookmarkButton.Text = _data.Bookmarks.Any(item => BrowserUrlComparer.Instance.Equals(item.Url, source)) ? "★" : "☆";
    }

    private void RebuildBookmarkBar()
    {
        foreach (Control control in _bookmarkBar.Controls.Cast<Control>().ToArray())
        {
            _bookmarkBar.Controls.Remove(control);
            control.Dispose();
        }
        foreach (var bookmark in _data.Bookmarks.Take(12))
        {
            var button = AddToolbarButton(_bookmarkBar, Truncate(bookmark.Title, 20), bookmark.Url,
                () => NavigateAddress(bookmark.Url));
            button.Height = 27;
            button.Font = new Font("Segoe UI", 8.5F);
        }
    }

    private void ShowLibrary(LibraryKind kind)
    {
        _libraryPanel?.Dispose();
        var title = kind switch
        {
            LibraryKind.Bookmarks => "Bookmarks",
            LibraryKind.History => "Browsing history",
            LibraryKind.Downloads => "Downloads",
            LibraryKind.Passwords => "Saved passwords",
            LibraryKind.Google => "Google account",
            LibraryKind.SitePermissions => "Site permissions",
            LibraryKind.Pdfs => "PDF documents",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        _libraryPanel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 360,
            BackColor = SurfaceColor,
            Padding = new Padding(16, 12, 16, 10)
        };
        var heading = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 36,
            ForeColor = TextColor,
            Font = new Font("Segoe UI Semibold", 13F)
        };
        var close = new Button
        {
            Text = "×",
            Dock = DockStyle.Right,
            Width = 34,
            FlatStyle = FlatStyle.Flat,
            ForeColor = TextColor,
            BackColor = SurfaceColor
        };
        close.FlatAppearance.BorderSize = 0;
        close.Click += (_, _) => CloseLibrary();
        heading.Controls.Add(close);
        _libraryPanel.Controls.Add(heading);

        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(0, 8, 4, 0),
            BackColor = SurfaceColor
        };
        _libraryPanel.Controls.Add(list);
        _views.Controls.Add(_libraryPanel);
        _libraryPanel.BringToFront();
        _libraryPanel.Controls.SetChildIndex(heading, 0);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = kind == LibraryKind.Google ? 72 : 38,
            WrapContents = kind == LibraryKind.Google,
            BackColor = SurfaceColor,
            Padding = new Padding(0, 0, 0, 4)
        };
        if (kind == LibraryKind.Bookmarks)
            AddToolbarButton(actions, "Import bookmarks", "Import bookmarks from an HTML or JSON file", ImportBookmarks);
        else if (kind == LibraryKind.Passwords)
            AddToolbarButton(actions, "Import CSV", "Import passwords from a browser export CSV file", ImportPasswords);
        else if (kind == LibraryKind.Google)
            BuildGoogleAccountActions(actions);
        else if (kind == LibraryKind.History)
            AddToolbarButton(actions, "Clear history", "Delete local browsing history", ClearHistory);
        else if (kind == LibraryKind.SitePermissions)
            AddToolbarButton(actions, "Set current site", "Allow or block a supported site permission", ConfigurePermissionForCurrentSite);
        else if (kind == LibraryKind.Pdfs)
        {
            AddToolbarButton(actions, "Save current page as PDF", "Print the current page to a PDF file", () => _ = PrintPageToPdfAsync());
            AddToolbarButton(actions, "Add PDF note", "Save a separate note about a downloaded PDF", AddPdfNote);
        }

        _libraryPanel.Controls.Add(actions);
        _libraryPanel.Controls.SetChildIndex(actions, 1);

        if (kind == LibraryKind.Bookmarks)
        {
            foreach (var entry in _data.Bookmarks.ToArray())
                AddLibraryRow(list, entry.Title, entry.Url, () => NavigateAddress(entry.Url),
                    () =>
                    {
                        _data.Bookmarks.Remove(entry);
                        _data.DeletedBookmarks.Add(new BookmarkTombstone(entry.Url, DateTimeOffset.UtcNow));
                        SaveData();
                        RebuildBookmarkBar();
                        ShowLibrary(kind);
                    });
        }
        else if (kind == LibraryKind.History)
        {
            foreach (var entry in _data.History)
            {
                var label = entry.Title + "  ·  " + entry.VisitedAt.LocalDateTime.ToString("g");
                AddLibraryRow(list, label, entry.Url, () => NavigateAddress(entry.Url), null);
            }
        }
        else if (kind == LibraryKind.Downloads)
        {
            foreach (var entry in _data.Downloads.AsEnumerable().Reverse())
                AddLibraryRow(list, entry.FileName + "  ·  " + entry.State, entry.Path,
                    () => { if (File.Exists(entry.Path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Path) { UseShellExecute = true }); },
                    null);
        }
        else if (kind == LibraryKind.Pdfs)
        {
            foreach (var entry in _data.Downloads.Where(item =>
                Path.GetExtension(item.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase)).Reverse())
            {
                var note = _data.PdfNotes.FirstOrDefault(item =>
                    string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
                var detail = note is null
                    ? $"{entry.State} · notes are stored separately from the PDF"
                    : $"Note: {Truncate(note.Text, 42)}";
                AddLibraryRow(list, entry.FileName, detail,
                    () => { if (File.Exists(entry.Path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Path) { UseShellExecute = true }); },
                    null);
            }
        }
        else if (kind == LibraryKind.SitePermissions)
        {
            var source = _activeTab?.View.CoreWebView2?.Source ?? "";
            AddLibraryRow(list, "Connection", SecurityDescription(source),
                () => { }, null);
            foreach (var setting in _data.SitePermissions.ToArray())
            {
                AddLibraryRow(list,
                    $"{setting.Origin} · {PermissionLabel(setting.Permission)}: {(setting.Allowed ? "Allowed" : "Blocked")}",
                    "Click × to remove this saved decision; the site will ask again next time.",
                    () =>
                    {
                        NavigateAddress(setting.Origin);
                        CloseLibrary();
                    },
                    () =>
                    {
                        _data.SitePermissions.Remove(setting);
                        SaveData();
                        ShowLibrary(kind);
                    });
            }
        }
        else if (kind == LibraryKind.Passwords)
        {
            var notice = new Label
            {
                Text = "Passwords are encrypted for this Windows account and are never synced to Drive.",
                Dock = DockStyle.Top,
                Height = 42,
                ForeColor = MutedColor,
                AutoSize = false
            };
            _libraryPanel.Controls.Add(notice);
            _libraryPanel.Controls.SetChildIndex(notice, 2);
            foreach (var entry in _passwordVault.Credentials)
                AddPasswordRow(list, entry);
        }
        else if (kind == LibraryKind.Google)
        {
            AddLibraryRow(
                list,
                _googleOperationInProgress
                    ? "Connecting to Google…"
                    : _googleAccount.IsConnected
                        ? $"Connected: {_googleAccount.AccountEmail ?? "Google account"}"
                        : "Google account not connected",
                _googleOperationInProgress
                    ? "Finish the Google approval in your browser. This panel updates when sign-in and sync finish."
                    : "Connect once, then use Sync now to merge bookmarks, history, and search preference.",
                () => { },
                null);
            AddLibraryRow(
                list,
                "Private Google Drive storage",
                "Browser data is stored in this app's private Drive area and uses your Google account quota. It may not appear in My Drive.",
                () => { },
                null);
            AddLibraryRow(
                list,
                "Passwords and Chrome bookmarks",
                "Passwords stay on this PC. To bring in Chrome bookmarks, export them as HTML and choose Bookmarks → Import bookmarks.",
                () => { },
                null);
        }
    }

    private void BuildGoogleAccountActions(FlowLayoutPanel actions)
    {
        if (_isPrivate)
            return;
        if (_googleOperationInProgress)
        {
            AddToolbarButton(actions, "Connecting…", "Waiting for Google sign-in and sync to finish", () => { }).Enabled = false;
            return;
        }

        if (!_googleAccount.IsConnected)
        {
            AddToolbarButton(actions,
                string.IsNullOrWhiteSpace(_googleAccount.ClientId) ? "Set up & sync" : "Connect & sync",
                "Connect your Google account and sync browser data", SignInAndSync);
            if (!string.IsNullOrWhiteSpace(_googleAccount.ClientId))
                AddToolbarButton(actions, "OAuth setup", "Review or change Google OAuth setup",
                    () => ConfigureGoogleClient());
        }
        else
        {
            AddToolbarButton(actions, "Sync now", "Merge and sync browser data with Google Drive", SyncGoogleData);
            AddToolbarButton(actions, "Reconnect", "Sign in to Google again and sync", SignInAndSync);
            AddToolbarButton(actions, "Disconnect", "Sign out of Google on this device", SignOutGoogle);
        }
    }

    private void ConfigurePermissionForCurrentSite()
    {
        var source = _activeTab?.View.CoreWebView2?.Source;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            MessageBox.Show(this, "Open a website before changing its permissions.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new Form
        {
            Text = "Site permissions",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(380, 185),
            Font = Font
        };
        var origin = new Label
        {
            Text = uri.GetLeftPart(UriPartial.Authority),
            Location = new Point(16, 16),
            Size = new Size(348, 24),
            AutoEllipsis = true
        };
        var kinds = new ComboBox
        {
            Location = new Point(16, 48),
            Width = 348,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        kinds.Items.AddRange([
            CoreWebView2PermissionKind.Camera,
            CoreWebView2PermissionKind.Microphone,
            CoreWebView2PermissionKind.Geolocation,
            CoreWebView2PermissionKind.Notifications
        ]);
        kinds.SelectedIndex = 0;
        var allow = new Button { Text = "Allow", Location = new Point(188, 132), Width = 78, DialogResult = DialogResult.OK };
        var block = new Button { Text = "Block", Location = new Point(98, 132), Width = 78, DialogResult = DialogResult.No };
        var cancel = new Button { Text = "Cancel", Location = new Point(278, 132), Width = 78, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange([origin, kinds, block, allow, cancel]);
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) is not (DialogResult.OK or DialogResult.No)
            || kinds.SelectedItem is not CoreWebView2PermissionKind selected)
            return;
        var allowed = dialog.DialogResult == DialogResult.OK;
        var site = uri.GetLeftPart(UriPartial.Authority);
        _data.SitePermissions.RemoveAll(item =>
            item.Origin.Equals(site, StringComparison.OrdinalIgnoreCase) && item.Permission == selected.ToString());
        _data.SitePermissions.Add(new SitePermissionSetting(site, selected.ToString(), allowed));
        SaveData();
        ShowLibrary(LibraryKind.SitePermissions);
    }

    private void AddPdfNote()
    {
        var pdfs = _data.Downloads.Where(item =>
            Path.GetExtension(item.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();
        if (pdfs.Count == 0)
        {
            MessageBox.Show(this, "There are no downloaded PDF files in this profile yet.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dialog = new Form
        {
            Text = "Add a PDF note",
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(460, 270),
            Font = Font
        };
        var pdf = new ComboBox
        {
            Location = new Point(14, 14),
            Width = 430,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = pdfs,
            DisplayMember = nameof(DownloadEntry.FileName)
        };
        var note = new TextBox
        {
            Location = new Point(14, 50),
            Size = new Size(430, 165),
            Multiline = true,
            ScrollBars = ScrollBars.Vertical
        };
        var save = new Button { Text = "Save note", Location = new Point(344, 225), Width = 100, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Location = new Point(244, 225), Width = 88, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange([pdf, note, save, cancel]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK || pdf.SelectedItem is not DownloadEntry selected)
            return;
        _data.PdfNotes.RemoveAll(item => string.Equals(item.Path, selected.Path, StringComparison.OrdinalIgnoreCase));
        _data.PdfNotes.Add(new PdfNoteEntry(selected.Path, note.Text));
        SaveData();
        MessageBox.Show(this, "This note is stored by NegaheNO beside the PDF record; it is not embedded as a PDF annotation.",
            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        ShowLibrary(LibraryKind.Pdfs);
    }

    private static string PermissionLabel(string permission) =>
        Enum.TryParse<CoreWebView2PermissionKind>(permission, out var kind)
            ? PermissionLabel(kind)
            : permission;

    private static string SecurityDescription(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri))
            return "No website is currently active.";
        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            ? "HTTPS encrypted connection; WebView2 handles TLS validation."
            : uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                ? "HTTP connection; traffic is not encrypted."
                : "This page does not use a website connection.";
    }

    private void ImportBookmarks()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import bookmarks",
            Filter = "Bookmark files (*.html;*.htm;*.json)|*.html;*.htm;*.json|HTML files (*.html;*.htm)|*.html;*.htm|JSON files (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var imported = BookmarkImporter.Read(dialog.FileName);
            var knownUrls = new HashSet<string>(_data.Bookmarks.Select(item => item.Url), BrowserUrlComparer.Instance);
            var additions = imported.Where(item => knownUrls.Add(item.Url)).ToList();
            if (additions.Count == 0)
            {
                MessageBox.Show(this, "No new bookmarks were found in that file.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (MessageBox.Show(this, $"Import {additions.Count} bookmark(s)?",
                "Import bookmarks", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            foreach (var bookmark in additions)
            {
                _data.DeletedBookmarks.RemoveAll(item =>
                    BrowserUrlComparer.Instance.Equals(item.Url, bookmark.Url));
                _data.Bookmarks.Add(bookmark);
            }

            SaveData();
            RebuildBookmarkBar();
            ShowLibrary(LibraryKind.Bookmarks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            MessageBox.Show(this, $"Bookmarks could not be imported.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ImportPasswords()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import saved passwords",
            Filter = "Browser password exports (*.csv)|*.csv|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var imported = PasswordCsvImporter.Read(dialog.FileName);
            if (MessageBox.Show(this,
                $"Import {imported.Count} password(s)? They will be encrypted for this Windows account and will not be sent to Google Drive.",
                "Import saved passwords", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
                return;

            _passwordVault.Import(imported);
            MessageBox.Show(this, $"Imported {imported.Count} password(s) into the local protected vault.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            ShowLibrary(LibraryKind.Passwords);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
        {
            MessageBox.Show(this, $"Passwords could not be imported.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void AddPasswordRow(FlowLayoutPanel list, StoredCredential credential)
    {
        var row = new Panel
        {
            Width = 310,
            Height = 88,
            BackColor = SurfaceColor,
            Margin = new Padding(0, 0, 0, 4)
        };
        var title = new Label
        {
            Text = Truncate(credential.Url, 45),
            Location = new Point(2, 4),
            Size = new Size(294, 22),
            ForeColor = TextColor,
            AutoEllipsis = true
        };
        row.Controls.Add(title);

        var copyUsername = new Button
        {
            Text = "Copy username",
            Location = new Point(2, 34),
            Size = new Size(122, 28),
            FlatStyle = FlatStyle.Flat,
            ForeColor = TextColor,
            BackColor = SurfaceColor
        };
        copyUsername.FlatAppearance.BorderColor = MutedColor;
        copyUsername.Click += (_, _) => CopyCredentialField(credential, copyPassword: false);
        row.Controls.Add(copyUsername);

        var copyPassword = new Button
        {
            Text = "Copy password",
            Location = new Point(130, 34),
            Size = new Size(122, 28),
            FlatStyle = FlatStyle.Flat,
            ForeColor = TextColor,
            BackColor = SurfaceColor
        };
        copyPassword.FlatAppearance.BorderColor = MutedColor;
        copyPassword.Click += (_, _) => CopyCredentialField(credential, copyPassword: true);
        row.Controls.Add(copyPassword);

        var remove = new Button
        {
            Text = "×",
            Location = new Point(266, 33),
            Size = new Size(35, 29),
            FlatStyle = FlatStyle.Flat,
            ForeColor = MutedColor,
            BackColor = SurfaceColor
        };
        remove.FlatAppearance.BorderSize = 0;
        remove.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Remove this saved password?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                _passwordVault.Remove(credential);
                ShowLibrary(LibraryKind.Passwords);
            }
        };
        row.Controls.Add(remove);
        list.Controls.Add(row);
    }

    private void CopyCredentialField(StoredCredential credential, bool copyPassword)
    {
        try
        {
            var secret = _passwordVault.Decrypt(credential);
            var value = copyPassword ? secret.Password : secret.Username;
            if (value.Length == 0)
            {
                MessageBox.Show(this, "This saved entry does not contain a username.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Clipboard.SetText(value);
            MessageBox.Show(this, copyPassword
                ? "Password copied. Clear your clipboard after use."
                : "Username copied.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or ExternalException or FormatException)
        {
            MessageBox.Show(this, $"The saved credential could not be decrypted or copied.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void ClearHistory()
    {
        if (_data.History.Count == 0)
            return;
        if (MessageBox.Show(this, "Delete all local browsing history?",
            "Clear history", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        if (_activeTab?.View.CoreWebView2 is { } core)
        {
            try
            {
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory);
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException)
            {
                MessageBox.Show(this, $"WebView2 browsing history could not be cleared.\n\n{ex.Message}",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        _data.History.Clear();
        _data.DeletedHistoryEntries.Clear();
        _data.HistoryClearedAt = DateTimeOffset.UtcNow;
        SaveData();
        ShowLibrary(LibraryKind.History);
    }

    private void ShowSettingsDialog()
    {
        using var dialog = new Form
        {
            Text = "Browser settings",
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = true,
            MaximizeBox = false,
            ClientSize = new Size(560, 650),
            MinimumSize = new Size(560, 600),
            BackColor = WindowColor,
            ForeColor = TextColor,
            Font = Font
        };
        var content = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(18)
        };
        var y = 12;
        void AddLabel(string text)
        {
            content.Controls.Add(new Label
            {
                Text = text,
                Location = new Point(0, y),
                AutoSize = true,
                ForeColor = TextColor
            });
            y += 24;
        }
        var searchEngine = new ComboBox
        {
            Location = new Point(0, y),
            Width = 500,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = SurfaceColor,
            ForeColor = TextColor
        };
        AddLabel("Search engine");
        searchEngine.Items.AddRange(["Google", "Bing", "DuckDuckGo"]);
        searchEngine.SelectedItem = searchEngine.Items.Contains(_data.Settings.SearchEngine)
            ? _data.Settings.SearchEngine
            : "Google";
        content.Controls.Add(searchEngine);
        y += 42;
        AddLabel("New-tab homepage URL (leave blank for NegaheNO home)");
        var homePage = new TextBox
        {
            Text = _data.Settings.HomePageUrl,
            Location = new Point(0, y),
            Width = 500
        };
        content.Controls.Add(homePage);
        y += 42;
        AddLabel("Websites to open at startup when no previous session exists (one URL per line)");
        var startupSites = new TextBox
        {
            Text = string.Join(Environment.NewLine, _data.Settings.StartupUrls),
            Location = new Point(0, y),
            Size = new Size(500, 70),
            Multiline = true,
            ScrollBars = ScrollBars.Vertical
        };
        content.Controls.Add(startupSites);
        y += 82;
        AddLabel("Accessibility");
        var zoom = new NumericUpDown
        {
            Location = new Point(0, y),
            Width = 100,
            Minimum = 50,
            Maximum = 200,
            Increment = 10,
            Value = Math.Clamp(_data.Settings.DefaultZoomPercent, 50, 200)
        };
        content.Controls.Add(new Label { Text = "Default zoom (%)", Location = new Point(112, y + 3), AutoSize = true });
        var fontSize = new NumericUpDown
        {
            Location = new Point(280, y),
            Width = 100,
            Minimum = 0,
            Maximum = 40,
            Value = Math.Clamp(_data.Settings.DefaultFontSize, 0, 40)
        };
        content.Controls.Add(new Label { Text = "Default font size (0 = site default)", Location = new Point(392, y + 3), AutoSize = true });
        content.Controls.AddRange([zoom, fontSize]);
        y += 40;
        var showBookmarks = new CheckBox
        {
            Text = "Show bookmarks toolbar",
            Checked = _data.Settings.ShowBookmarksBar,
            Location = new Point(0, y),
            AutoSize = true
        };
        content.Controls.Add(showBookmarks);
        y += 36;
        AddLabel("Keyboard shortcuts — select a field and press the desired key combination");
        var shortcuts = new Dictionary<string, TextBox>();
        foreach (var binding in DefaultShortcuts())
        {
            content.Controls.Add(new Label
            {
                Text = ShortcutLabel(binding.Key),
                Location = new Point(0, y + 4),
                Width = 190
            });
            var input = new TextBox
            {
                ReadOnly = true,
                Location = new Point(200, y),
                Width = 140,
                Text = ShortcutText((Keys)_data.Settings.KeyboardShortcuts.GetValueOrDefault(binding.Key, (int)binding.Value))
            };
            input.KeyDown += (_, e) =>
            {
                if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu)
                    return;
                var modifiers = e.Modifiers & (Keys.Control | Keys.Alt | Keys.Shift);
                var value = e.KeyCode | modifiers;
                input.Tag = (int)value;
                input.Text = ShortcutText(value);
                e.SuppressKeyPress = true;
                e.Handled = true;
            };
            shortcuts.Add(binding.Key, input);
            content.Controls.Add(input);
            y += 32;
        }
        dialog.Controls.Add(content);
        var save = new Button
        {
            Text = "Save",
            DialogResult = DialogResult.OK,
            Dock = DockStyle.Right,
            Width = 90,
            BackColor = AccentColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Dock = DockStyle.Right,
            Width = 90
        };
        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK || searchEngine.SelectedItem is not string selected)
            return;

        var homepage = homePage.Text.Trim();
        if (homepage.Length > 0 && (!Uri.TryCreate(homepage, UriKind.Absolute, out var homeUri)
            || homeUri.Scheme is not ("http" or "https")))
        {
            MessageBox.Show(this, "Homepage must be an HTTP or HTTPS URL, or blank.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var startupUrls = startupSites.Lines.Select(line => line.Trim())
            .Where(line => line.Length > 0).ToList();
        if (startupUrls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")))
        {
            MessageBox.Show(this, "Every startup site must be an HTTP or HTTPS URL.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var keyBindings = DefaultShortcuts().ToDictionary(pair => pair.Key, pair =>
            (int)(shortcuts[pair.Key].Tag is int value ? (Keys)value : pair.Value));
        if (keyBindings.Values.Distinct().Count() != keyBindings.Count)
        {
            MessageBox.Show(this, "Each keyboard shortcut must be unique.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _data.Settings.SearchEngine = selected;
        _data.Settings.HomePageUrl = homepage;
        _data.Settings.StartupUrls = startupUrls;
        _data.Settings.DefaultZoomPercent = (int)zoom.Value;
        _data.Settings.DefaultFontSize = (int)fontSize.Value;
        _data.Settings.ShowBookmarksBar = showBookmarks.Checked;
        _data.Settings.KeyboardShortcuts = keyBindings;
        _data.Settings.UpdatedAt = DateTimeOffset.UtcNow;
        _bookmarkBar.Visible = showBookmarks.Checked;
        foreach (var tab in _browserTabs)
            ApplyAccessibilitySettings(tab);
        SaveData();
    }

    private static IReadOnlyDictionary<string, Keys> DefaultShortcuts() => new Dictionary<string, Keys>
    {
        ["NewTab"] = Keys.Control | Keys.T,
        ["CloseTab"] = Keys.Control | Keys.W,
        ["NextTab"] = Keys.Control | Keys.Tab,
        ["PreviousTab"] = Keys.Control | Keys.Shift | Keys.Tab,
        ["FocusAddress"] = Keys.Control | Keys.L,
        ["Reload"] = Keys.Control | Keys.R,
        ["SearchTabs"] = Keys.Control | Keys.Shift | Keys.A,
        ["Bookmark"] = Keys.Control | Keys.D
    };

    private static string ShortcutLabel(string action) => action switch
    {
        "NewTab" => "New tab",
        "CloseTab" => "Close tab",
        "NextTab" => "Next tab",
        "PreviousTab" => "Previous tab",
        "FocusAddress" => "Focus address bar",
        "Reload" => "Reload page",
        "SearchTabs" => "Search open tabs",
        "Bookmark" => "Bookmark page",
        _ => action
    };

    private static string ShortcutText(Keys keys) =>
        new KeysConverter().ConvertToString(keys) ?? keys.ToString();

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var bindings = DefaultShortcuts().ToDictionary(pair => pair.Key,
            pair => (Keys)_data.Settings.KeyboardShortcuts.GetValueOrDefault(pair.Key, (int)pair.Value));
        var action = bindings.FirstOrDefault(pair => pair.Value == keyData).Key;
        switch (action)
        {
            case "NewTab":
                AddTab();
                return true;
            case "CloseTab":
                if (_activeTab is not null && _browserTabs.Count > 1)
                    CloseTab(_activeTab);
                return true;
            case "NextTab":
            case "PreviousTab":
                if (_browserTabs.Count > 0)
                {
                    var direction = action == "NextTab" ? 1 : -1;
                    var index = (_browserTabs.IndexOf(_activeTab!) + direction + _browserTabs.Count) % _browserTabs.Count;
                    ActivateTab(_browserTabs[index]);
                }
                return true;
            case "FocusAddress":
                _address.Focus();
                _address.SelectAll();
                return true;
            case "Reload":
                _activeTab?.View.CoreWebView2?.Reload();
                return true;
            case "SearchTabs":
                SearchOpenTabs();
                return true;
            case "Bookmark":
                ToggleBookmark();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private async void ShowAboutDialog()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
        if (MessageBox.Show(this,
            $"NegaheNO Web Browser {version}\nWebView2 runtime: {typeof(CoreWebView2).Assembly.GetName().Version}\n\nCheck the official release channel for an update?",
            "About & updates", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
            return;

        try
        {
            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            var update = await BrowserUpdateChecker.CheckAsync(currentVersion);
            if (update is null)
            {
                MessageBox.Show(this, "No newer release is currently available.",
                    "NegaheNO Web Browser", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (MessageBox.Show(this,
                $"Version {update.Version} is available. Open its official release page to review and download the installer?",
                "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(update.ReleasePageUrl.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
            or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, $"The release channel could not be checked.\n\n{ex.Message}",
                "NegaheNO Web Browser", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void ValidateSettings(BrowserSettings settings)
    {
        settings.StartupUrls ??= [];
        settings.KeyboardShortcuts ??= [];
        if (settings.SearchEngine is not ("Google" or "Bing" or "DuckDuckGo"))
            settings.SearchEngine = "Google";
        if (!string.IsNullOrWhiteSpace(settings.HomePageUrl)
            && (!Uri.TryCreate(settings.HomePageUrl, UriKind.Absolute, out var home)
                || home.Scheme is not ("http" or "https")))
            throw new InvalidDataException("Backup contains an invalid home page URL.");
        if (settings.StartupUrls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")))
            throw new InvalidDataException("Backup contains an invalid startup URL.");
        settings.DefaultZoomPercent = Math.Clamp(settings.DefaultZoomPercent, 50, 200);
        settings.DefaultFontSize = Math.Clamp(settings.DefaultFontSize, 0, 40);
        foreach (var shortcut in DefaultShortcuts())
            settings.KeyboardShortcuts.TryAdd(shortcut.Key, (int)shortcut.Value);
    }

    private bool ConfigureGoogleClient()
    {
        using var dialog = new Form
        {
            Text = "Google account setup",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(580, 310),
            BackColor = WindowColor,
            ForeColor = TextColor,
            Font = Font
        };
        var info = new Label
        {
            Text = "One-time setup in Google Cloud:\n1. Create a project and enable the Google Drive API.\n2. Configure the OAuth consent screen; if it is in Testing, add your Google account as a test user.\n3. Create an OAuth client ID for a Desktop app, then copy its client ID here. No client secret is needed.",
            Location = new Point(18, 16),
            Size = new Size(544, 100),
            ForeColor = TextColor
        };
        var clientIdLabel = new Label
        {
            Text = "Desktop app client ID",
            Location = new Point(18, 120),
            AutoSize = true
        };
        var clientId = new TextBox
        {
            Text = _googleAccount.ClientId ?? "",
            Location = new Point(18, 145),
            Size = new Size(544, 28),
            BackColor = SurfaceColor,
            ForeColor = TextColor
        };
        var openCloudConsole = new LinkLabel
        {
            Text = "Open Google Cloud Console",
            Location = new Point(18, 185),
            AutoSize = true
        };
        openCloudConsole.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(
                    "https://console.cloud.google.com/auth/clients") { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                MessageBox.Show(dialog, $"Google Cloud Console could not be opened.\n\n{ex.Message}",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var save = new Button
        {
            Text = "Save & continue",
            DialogResult = DialogResult.OK,
            Location = new Point(407, 250),
            Size = new Size(155, 34)
        };
        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Location = new Point(317, 250),
            Size = new Size(82, 34)
        };
        dialog.Controls.AddRange([info, clientIdLabel, clientId, openCloudConsole, save, cancel]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return false;

        try
        {
            if (_googleAccount.IsConnected
                && !string.Equals(clientId.Text.Trim(), _googleAccount.ClientId, StringComparison.Ordinal))
            {
                MessageBox.Show(this,
                    "Disconnect the current Google account before changing its OAuth client ID.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            _googleAccount.SaveClientId(clientId.Text);
            return true;
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Google OAuth settings could not be saved.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private async void SignInAndSync()
    {
        if (_googleOperationInProgress)
            return;

        _googleOperationInProgress = true;
        ShowLibrary(LibraryKind.Google);
        try
        {
            if (string.IsNullOrWhiteSpace(_googleAccount.ClientId) && !ConfigureGoogleClient())
                return;

            await _googleAccount.SignInAsync();
            var result = await SyncGoogleDataCoreAsync();
            MessageBox.Show(this,
                $"Signed in as {_googleAccount.AccountEmail} and synced {result.BookmarkCount} bookmark(s) and {result.HistoryCount} history item(s).",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException
            or CryptographicException or InvalidDataException or OperationCanceledException or SocketException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Google sign-in or sync failed.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _googleOperationInProgress = false;
            if (!IsDisposed)
                ShowLibrary(LibraryKind.Google);
        }
    }

    private async void SyncGoogleData()
    {
        if (_googleOperationInProgress)
            return;

        _googleOperationInProgress = true;
        ShowLibrary(LibraryKind.Google);
        try
        {
            var result = await SyncGoogleDataCoreAsync();
            MessageBox.Show(this,
                $"Synced {result.BookmarkCount} bookmark(s) and {result.HistoryCount} history item(s) with {_googleAccount.AccountEmail}.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException
            or CryptographicException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Google Drive sync failed. Check your connection and account storage quota.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _googleOperationInProgress = false;
            if (!IsDisposed)
                ShowLibrary(LibraryKind.Google);
        }
    }

    private async Task<GoogleSyncSummary> SyncGoogleDataCoreAsync()
    {
        var local = new BrowserSyncData
        {
            Bookmarks = _data.Bookmarks.ToList(),
            DeletedBookmarks = _data.DeletedBookmarks.ToList(),
            History = _data.History.ToList(),
            DeletedHistoryEntries = _data.DeletedHistoryEntries.ToList(),
            HistoryClearedAt = _data.HistoryClearedAt,
            Settings = _data.Settings,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var merged = await _driveSync.SyncAsync(local);
        _data.Bookmarks = merged.Bookmarks;
        _data.DeletedBookmarks = merged.DeletedBookmarks;
        _data.History = merged.History;
        _data.DeletedHistoryEntries = merged.DeletedHistoryEntries;
        _data.HistoryClearedAt = merged.HistoryClearedAt;
        _data.Settings = merged.Settings;
        ValidateSettings(_data.Settings);
        SaveData();
        _bookmarkBar.Visible = _data.Settings.ShowBookmarksBar;
        RebuildBookmarkBar();
        UpdateBookmarkButton();
        return new GoogleSyncSummary(_data.Bookmarks.Count, _data.History.Count);
    }

    private sealed record GoogleSyncSummary(int BookmarkCount, int HistoryCount);

    private async void SignOutGoogle()
    {
        try
        {
            await _googleAccount.SignOutAsync();
            MessageBox.Show(this,
                "Google sign-in was removed from this device. The browser data already stored in Google Drive was not deleted.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            ShowLibrary(LibraryKind.Google);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or CryptographicException)
        {
            MessageBox.Show(this, $"Google sign-out failed.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            ShowLibrary(LibraryKind.Google);
        }
    }

    private void AddLibraryRow(FlowLayoutPanel list, string title, string detail, Action open, Action? remove)
    {
        var row = new Panel { Width = 310, Height = 62, BackColor = SurfaceColor, Margin = new Padding(0, 0, 0, 4) };
        var link = new LinkLabel
        {
            Text = Truncate(title, 48),
            AutoEllipsis = true,
            LinkColor = TextColor,
            ActiveLinkColor = TextColor,
            VisitedLinkColor = MutedColor,
            Location = new Point(2, 5),
            Size = new Size(remove is null ? 300 : 260, 24),
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        link.Click += (_, _) => open();
        row.Controls.Add(link);
        var urlLabel = new Label
        {
            Text = Truncate(detail, 47),
            AutoEllipsis = true,
            ForeColor = MutedColor,
            Location = new Point(3, 30),
            Size = new Size(295, 22)
        };
        row.Controls.Add(urlLabel);
        if (remove is not null)
        {
            var removeButton = new Button
            {
                Text = "×",
                Location = new Point(270, 2),
                Size = new Size(34, 28),
                FlatStyle = FlatStyle.Flat,
                ForeColor = MutedColor,
                BackColor = SurfaceColor
            };
            removeButton.FlatAppearance.BorderSize = 0;
            removeButton.Click += (_, _) => remove();
            row.Controls.Add(removeButton);
        }
        list.Controls.Add(row);
    }

    private void CloseLibrary()
    {
        _libraryPanel?.Dispose();
        _libraryPanel = null;
    }

    private void TrackDownload(CoreWebView2DownloadStartingEventArgs args)
    {
        var name = Path.GetFileName(args.ResultFilePath);
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(new Uri(args.DownloadOperation.Uri).LocalPath);
        if (string.IsNullOrWhiteSpace(name))
            name = "download";
        var extension = Path.GetExtension(name);
        var uri = Uri.TryCreate(args.DownloadOperation.Uri, UriKind.Absolute, out var downloadUri)
            ? downloadUri
            : null;
        var potentiallyRisky = extension.ToLowerInvariant() is ".exe" or ".msi" or ".bat" or ".cmd"
            or ".ps1" or ".scr" or ".js" or ".vbs" or ".com" or ".reg" or ".hta";
        if (potentiallyRisky || uri?.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) == true)
        {
            var reason = potentiallyRisky
                ? $"The file '{name}' can run code or change system settings."
                : "This file is being downloaded over an unencrypted HTTP connection.";
            if (MessageBox.Show(this, $"{reason}\n\nContinue downloading only if you trust the source.",
                "Download safety warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                args.Cancel = true;
                return;
            }
        }

        var downloadsDirectory = _downloadsFolder;
        Directory.CreateDirectory(downloadsDirectory);
        var destination = Path.Combine(downloadsDirectory, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var counter = 1;
        while (File.Exists(destination))
            destination = Path.Combine(downloadsDirectory, $"{stem} ({counter++}){extension}");
        args.ResultFilePath = destination;

        var item = new DownloadEntry(name, destination, args.DownloadOperation.Uri, "In progress");
        _data.Downloads.Add(item);
        SaveData();
        args.DownloadOperation.StateChanged += (_, _) =>
        {
            item.State = args.DownloadOperation.State.ToString();
            if (args.DownloadOperation.State == CoreWebView2DownloadState.Completed)
                item.Path = args.DownloadOperation.ResultFilePath;
            SaveData();
        };
    }

    private void SaveData()
    {
        try
        {
            Directory.CreateDirectory(_dataFolder);
            var temporaryFile = _dataFile + ".tmp";
            File.WriteAllText(temporaryFile,
                JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryFile, _dataFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Browser data could not be saved.\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static BrowserData LoadData(string dataFile)
    {
        try
        {
            if (File.Exists(dataFile))
            {
                var data = JsonSerializer.Deserialize<BrowserData>(File.ReadAllText(dataFile)) ?? new BrowserData();
                data.Bookmarks ??= [];
                data.DeletedBookmarks ??= [];
                data.History ??= [];
                data.DeletedHistoryEntries ??= [];
                data.Downloads ??= [];
                data.Settings ??= new BrowserSettings();
                data.SitePermissions ??= [];
                data.PdfNotes ??= [];
                ValidateSettings(data.Settings);
                return data;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Saved browser data could not be loaded. A fresh profile will be used.\n\n{ex.Message}",
                "NegaheNO Web Browser", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return new BrowserData();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private static string HomePage => """
        <!doctype html>
        <html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>New Tab</title>
        <style>
          *{box-sizing:border-box}body{margin:0;background:radial-gradient(ellipse at 50% 38%,#fff 0%,#faf9ff 48%,#efedf8 100%);color:#282539;font:16px "Segoe UI",sans-serif}
          main{min-height:100vh;display:flex;flex-direction:column;justify-content:center;align-items:center;text-align:center;padding:24px}
          .logo{display:block;width:min(440px,85vw);height:auto;margin:0 0 24px;border-radius:14px;box-shadow:0 12px 40px #36305118}
          p{color:#6a667d;margin:0 0 28px}
          form{display:flex;width:min(620px,85vw);height:54px;background:#fff;border:1px solid #dcd9e8;border-radius:28px;padding:5px 8px 5px 22px;box-shadow:0 5px 20px #36305112}
          input{flex:1;min-width:0;background:transparent;border:0;outline:0;color:#282539;font:16px "Segoe UI",sans-serif}
          button{border:0;border-radius:23px;background:#6f4cc3;color:#fff;padding:0 22px;font-weight:600;cursor:pointer}
        </style>
        <main><img class="logo" src="LOGO_DATA_URI" alt="NegaheNO Web Browser">
        <p>A simpler place to browse the web</p>
        <form id="search"><input id="query" autofocus placeholder="Search Google or enter a website">
        <button>Search</button></form></main>
        <script>
          document.getElementById('search').addEventListener('submit',e=>{
            e.preventDefault();const q=document.getElementById('query').value.trim();
            if(q)window.chrome.webview.postMessage('search:'+encodeURIComponent(q));
          });
        </script></html>
        """.Replace("LOGO_DATA_URI", LogoDataUri, StringComparison.Ordinal);
}

internal sealed class BrowserMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Color.White;
    public override Color MenuBorder => Color.FromArgb(224, 221, 235);
    public override Color MenuItemSelected => Color.FromArgb(239, 236, 248);
    public override Color MenuItemBorder => Color.FromArgb(239, 236, 248);
    public override Color ImageMarginGradientBegin => Color.White;
    public override Color ImageMarginGradientMiddle => Color.White;
    public override Color ImageMarginGradientEnd => Color.White;
    public override Color SeparatorDark => Color.FromArgb(229, 226, 238);
    public override Color SeparatorLight => Color.White;
}

internal sealed class BrowserTab(
    Panel page, WebView2 view, Button tabButton,
    Panel loadingOverlay, FadingLogoPictureBox loadingLogo, Label loadingText,
    System.Windows.Forms.Timer loadingTimer)
{
    public Panel Page { get; } = page;
    public WebView2 View { get; } = view;
    public Button TabButton { get; } = tabButton;
    public Panel LoadingOverlay { get; } = loadingOverlay;
    public FadingLogoPictureBox LoadingLogo { get; } = loadingLogo;
    public Label LoadingText { get; } = loadingText;
    private System.Windows.Forms.Timer LoadingTimer { get; } = loadingTimer;
    private bool _fadeIn = true;
    private const float MinimumLogoOpacity = 0.2f;
    private const float OpacityStep = 0.04f;
    private readonly LoadingNavigationState _loadingNavigationState = new();
    public bool IsPinned { get; set; }
    public string? Group { get; set; }
    public string LastKnownAddress { get; set; } = "";

    public void RequestLoadingIndicator() => _loadingNavigationState.Request();

    public bool ShouldShowLoadingIndicator(string address) =>
        _loadingNavigationState.OnNavigationStarting(address);

    public void CompleteLoadingNavigation() => _loadingNavigationState.Complete();

    public void ShowLoadingIndicator()
    {
        LoadingLogo.Visible = true;
        LoadingLogo.ImageOpacity = MinimumLogoOpacity;
        _fadeIn = true;
        LoadingOverlay.Visible = true;
        LoadingOverlay.BringToFront();
        LoadingTimer.Start();
    }

    public void AdvanceLoadingAnimation()
    {
        var opacity = LoadingLogo.ImageOpacity + (_fadeIn ? OpacityStep : -OpacityStep);
        if (opacity >= 1f)
        {
            opacity = 1f;
            _fadeIn = false;
        }
        else if (opacity <= MinimumLogoOpacity)
        {
            opacity = MinimumLogoOpacity;
            _fadeIn = true;
        }

        LoadingLogo.ImageOpacity = opacity;
    }

    public void HideLoadingIndicator()
    {
        LoadingTimer.Stop();
        LoadingLogo.Visible = true;
        LoadingLogo.ImageOpacity = 1f;
        LoadingOverlay.Visible = false;
    }

    public void DisposeLoadingIndicator()
    {
        HideLoadingIndicator();
        LoadingTimer.Dispose();
        LoadingLogo.Image?.Dispose();
    }
}

internal sealed class LoadingNavigationState
{
    private bool _requested;
    private bool _active;

    public void Request() => _requested = true;

    public bool OnNavigationStarting(string address)
    {
        if (_requested)
        {
            _requested = false;
            _active = BrowserForm.ShouldShowLoadingIndicator(address);
        }

        return _active;
    }

    public void Complete()
    {
        _requested = false;
        _active = false;
    }
}

internal sealed class FadingLogoPictureBox : PictureBox
{
    private float _imageOpacity = 1f;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public float ImageOpacity
    {
        get => _imageOpacity;
        set
        {
            _imageOpacity = Math.Clamp(value, 0f, 1f);
            Invalidate();
        }
    }

    public FadingLogoPictureBox()
    {
        SetStyle(ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;

        var scale = Math.Min((float)ClientSize.Width / Image.Width, (float)ClientSize.Height / Image.Height);
        var width = Math.Max(1, (int)(Image.Width * scale));
        var height = Math.Max(1, (int)(Image.Height * scale));
        var destination = new Rectangle(
            (ClientSize.Width - width) / 2,
            (ClientSize.Height - height) / 2,
            width,
            height);
        using var attributes = new System.Drawing.Imaging.ImageAttributes();
        var colorMatrix = new System.Drawing.Imaging.ColorMatrix { Matrix33 = ImageOpacity };
        attributes.SetColorMatrix(colorMatrix, System.Drawing.Imaging.ColorMatrixFlag.Default,
            System.Drawing.Imaging.ColorAdjustType.Bitmap);
        e.Graphics.DrawImage(Image, destination, 0, 0, Image.Width, Image.Height,
            GraphicsUnit.Pixel, attributes);
    }
}

internal sealed class BrowserData
{
    public BrowserData() { }

    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public List<BookmarkTombstone> DeletedBookmarks { get; set; } = [];
    public List<HistoryEntry> History { get; set; } = [];
    public List<HistoryEntry> DeletedHistoryEntries { get; set; } = [];
    public DateTimeOffset HistoryClearedAt { get; set; }
    public List<DownloadEntry> Downloads { get; set; } = [];
    public List<SitePermissionSetting> SitePermissions { get; set; } = [];
    public List<PdfNoteEntry> PdfNotes { get; set; } = [];
    public BrowserSettings Settings { get; set; } = new();
}

internal sealed class SitePermissionSetting(string origin, string permission, bool allowed)
{
    public string Origin { get; set; } = origin;
    public string Permission { get; set; } = permission;
    public bool Allowed { get; set; } = allowed;
}

internal sealed class PdfNoteEntry(string path, string text)
{
    public string Path { get; set; } = path;
    public string Text { get; set; } = text;
}

internal sealed class BrowserBackupPayload
{
    public int Version { get; set; } = 1;
    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public BrowserSettings Settings { get; set; } = new();
}

internal sealed class BookmarkEntry
{
    public BookmarkEntry() { }
    public BookmarkEntry(string url, string title)
    {
        Url = url;
        Title = title;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class HistoryEntry
{
    public HistoryEntry() { }
    public HistoryEntry(string url, string title, DateTimeOffset visitedAt)
    {
        Url = url;
        Title = title;
        VisitedAt = visitedAt;
    }

    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset VisitedAt { get; set; }
}

internal sealed class BookmarkTombstone
{
    public BookmarkTombstone() { }
    public BookmarkTombstone(string url, DateTimeOffset updatedAt)
    {
        Url = url;
        UpdatedAt = updatedAt;
    }

    public string Url { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class DownloadEntry
{
    public DownloadEntry() { }
    public DownloadEntry(string fileName, string path, string url, string state)
    {
        FileName = fileName;
        Path = path;
        Url = url;
        State = state;
        StartedAt = DateTimeOffset.UtcNow;
    }

    public string FileName { get; set; } = "";
    public string Path { get; set; } = "";
    public string Url { get; set; } = "";
    public string State { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
}

internal enum LibraryKind
{
    Bookmarks,
    History,
    Downloads,
    Passwords,
    Google,
    SitePermissions,
    Pdfs
}
