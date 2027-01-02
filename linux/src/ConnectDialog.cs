using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Orbit;

/// <summary>"Connect to server" (SMB, SFTP, WebDAV, and unified rclone cloud services) and the sign-in prompt for servers.</summary>
public sealed class ConnectDialog : OrbitWindow
{
    public ServerEntry Result { get; private set; }
    public string Password { get; private set; }
    public string UserName { get; private set; }
    public bool Save { get; private set; }
    /// <summary>Set when the user chose "Open" for an automatically detected desktop sync folder.</summary>
    public string OpenPath { get; private set; }
    /// <summary>rclone remote names permanently deleted while this dialog was open.</summary>
    public HashSet<string> DeletedRemotes { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Called immediately after a remote is deleted so the sidebar updates live.</summary>
    public Action<string> OnRemoteDeleted { get; set; }

    sealed record RemoteChoice(CloudRemote Remote)
    {
        public override string ToString()
        {
            var known = CloudProviders.Find(Remote.Type);
            var label = known != null ? Loc.T(known.Name).Split('(')[0].Trim() : Remote.Type;
            return $"{Remote.Name}  ·  {label} ({Remote.Type})";
        }
    }

    sealed record ProviderChoice(CloudProvider Provider)
    {
        public override string ToString() => Loc.T(Provider.Name);
    }

    static readonly FontFamily MonoFont = new("JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, monospace");
    static readonly Regex ProfileNameRx = new("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.Compiled);

    readonly bool passwordOnly;
    readonly ServerEntry editingEntry;
    RadioButton rbSmb, rbSftp, rbDav, rbRclone;
    RadioButton rbModeConfigured, rbModeAdd;
    TextBox hostBox, portBox, pathBox, userBox, keyBox, nameBox, pwBox, profileNameBox;
    TextBlock pathLabel, protoHint, errorText, pwLabel, message;
    TextBlock prereqDetail, prereqCmdText, configuredStatus, noticeText;
    TextBlock guideTitle, guideBadgeText, guideSummary, guideSteps, guideSyncText, setupCmdText, appCmdLabel, appCmdText;
    Border prereqCard, localSyncCard, guideSyncBanner, guideBadge, setupCmdBox, appCmdBox;
    StackPanel localSyncRows, configuredPanel, configuredEmpty, configuredPicker, addPanel, appCmdPanel;
    StackPanel serverFields, cloudPanel, keyPanel, passwordPanel, savePanel, fullForm, userPanel;
    ComboBox configuredBox, providerBox;
    CheckBox httpsCheck, saveCheck, showAllBackendsCheck;
    Button okBtn, rcloneGetBtn, fuseGetBtn, prereqCopyBtn, prereqInstallBtn, deleteRemoteBtn;
    Button guideSyncOpenBtn, setupCopyBtn, appCopyBtn, setupTermBtn, guideDownloadBtn, guideConsoleBtn, guideDocsBtn;

    string activeProto = "smb";
    string cloudMode = "configured"; // configured | add
    string selectedRemoteName;
    int cloudRequest;
    bool rcloneAvailable, fuseAvailable;
    bool profileNameEdited;
    bool suppressProfileText;
    bool launchedTerminalSetup;
    HashSet<string> remotesBeforeTerminal;
    List<CloudRemote> remotes = new();
    List<CloudBackendInfo> allBackends = new();
    List<CloudFolders.Cloud> detectedSync = new();
    string matchedSyncPath;

    /// <summary>Full "connect to server" form. Pass an entry to edit it.</summary>
    public ConnectDialog(Window owner, ServerEntry edit = null)
    {
        editingEntry = edit;
        selectedRemoteName = edit?.IsCloud == true ? edit.Host : null;
        BuildUi(edit != null ? Loc.T("Edit server") : Loc.T("Connect to server"));
        if (edit != null)
        {
            activeProto = edit.IsCloud ? "rclone" : edit.Protocol is "sftp" or "webdav" ? edit.Protocol : "smb";
            rbSmb.IsChecked = activeProto == "smb";
            rbSftp.IsChecked = activeProto == "sftp";
            rbDav.IsChecked = activeProto == "webdav";
            rbRclone.IsChecked = activeProto == "rclone";
            hostBox.Text = edit.Host;
            portBox.Text = edit.Port > 0 ? edit.Port.ToString() : "";
            pathBox.Text = edit.Path;
            userBox.Text = edit.User;
            keyBox.Text = edit.KeyFile;
            httpsCheck.IsChecked = edit.Https;
            nameBox.Text = edit.Name;
            okBtn.Content = Loc.T("Save and connect");
        }
        Proto_Changed();
        Opened += (_, _) => { if (!IsCloud) hostBox.Focus(); };
        Activated += (_, _) =>
        {
            if (!passwordOnly && IsCloud && launchedTerminalSetup)
                RefreshCloud(selectNewFromTerminal: true);
        };
    }

    /// <summary>Password prompt for a server (optionally asking for the username too).</summary>
    public ConnectDialog(Window owner, string title, string msg, bool askUser = false, string user = null, bool kept = false)
    {
        passwordOnly = true;
        BuildUi(title);
        message.Text = msg;
        message.IsVisible = true;
        fullForm.IsVisible = false;
        savePanel.IsVisible = false;
        passwordPanel.IsVisible = true;
        userPanel.IsVisible = askUser;
        userBox.Text = user ?? Environment.UserName;
        pwLabel.Text = Loc.T(kept ? "Password (saved in the system keyring)" : askUser ? "Password (not saved)" : "Password or key passphrase (not saved)");
        Opened += (_, _) => { if (askUser && string.IsNullOrEmpty(user)) userBox.Focus(); else pwBox.Focus(); };
    }

    string Proto => activeProto;
    bool IsCloud => activeProto == "rclone";
    CloudProvider SelectedProvider => (providerBox?.SelectedItem as ProviderChoice)?.Provider ?? CloudProviders.Curated[0];
    CloudRemote SelectedRemote => (configuredBox?.SelectedItem as RemoteChoice)?.Remote;

    static TextBlock Label(string text, double top = 10) =>
        new TextBlock { Text = Loc.T(text), FontSize = 12, Margin = new Thickness(0, top, 0, 4) }.Brush(TextBlock.ForegroundProperty, "MutedBrush");

    static Border Card(Control child, double top = 0)
    {
        var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12), Margin = new Thickness(0, top, 0, 0), Child = child };
        return b.Brush(Border.BackgroundProperty, "PanelBg").Brush(Border.BorderBrushProperty, "LineBrush");
    }

    (Border Box, TextBlock Text, Button Copy) MakeCommandBox(string copyTip = null)
    {
        var txt = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        }.Brush(TextBlock.ForegroundProperty, "TextBrush");
        var copy = Ui.Dlg(Loc.T("Copy"));
        copy.MinWidth = 0;
        copy.Padding = new Thickness(10, 4);
        copy.FontSize = 12;
        copy.Margin = new Thickness(8, 0, 0, 0);
        copy.VerticalAlignment = VerticalAlignment.Center;
        if (copyTip != null) ToolTip.SetTip(copy, copyTip);
        copy.Click += async (_, _) => await CopyWithFeedback(txt.Text, copy);
        var dock = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        dock.Children.Add(copy);
        dock.Children.Add(txt);
        var box = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = dock
        }.Brush(Border.BackgroundProperty, "InputBg").Brush(Border.BorderBrushProperty, "LineBrush");
        return (box, txt, copy);
    }

    async Task CopyWithFeedback(string text, Button btn)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var cb = Clipboard;
            if (cb != null) await cb.SetTextAsync(text);
            var old = btn.Content;
            btn.Content = Loc.T("Copied");
            await Task.Delay(1400);
            btn.Content = old;
        }
        catch { }
    }

    void BuildUi(string title)
    {
        Title = title;
        Width = 650;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        var root = new StackPanel { Margin = new Thickness(22, 0, 22, 20) };
        var head = new DockPanel { Height = 44 };
        var x = Ui.Icon("\uE711", 11);
        x.Margin = new Thickness(0, 0, -12, 0);
        x.Click += (_, _) => Close(false);
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        head.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DragArea(head);
        root.Children.Add(head);
        message = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 2, 0, 4) }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        root.Children.Add(message);

        fullForm = new StackPanel();
        rbSmb = Ui.Seg(Loc.T("SMB / Samba"), "proto", true);
        rbSftp = Ui.Seg(Loc.T("SFTP (SSH)"), "proto");
        rbDav = Ui.Seg(Loc.T("WebDAV"), "proto");
        rbRclone = Ui.Seg(Loc.T("rclone"), "proto");
        foreach (var (rb, pid) in new[] { (rbSmb, "smb"), (rbSftp, "sftp"), (rbDav, "webdav"), (rbRclone, "rclone") })
        {
            var id = pid;
            rb.IsCheckedChanged += (_, _) =>
            {
                if (rb.IsChecked == true && activeProto != id)
                {
                    activeProto = id;
                    Proto_Changed();
                }
            };
        }
        var bar = Ui.SegBar(rbSmb, rbSftp, rbDav, rbRclone);
        bar.Margin = new Thickness(0, 4, 0, 2);
        fullForm.Children.Add(bar);
        protoHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(2, 8, 0, 0) }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        fullForm.Children.Add(protoHint);

        // Classic network fields (SMB / SFTP / WebDAV)
        serverFields = new StackPanel();
        var hostGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,90") };
        var hostCol = new StackPanel();
        hostCol.Children.Add(Label("Server (host name or IP)"));
        hostBox = Ui.Field();
        hostCol.Children.Add(hostBox);
        hostGrid.Children.Add(hostCol);
        var portCol = new StackPanel();
        Grid.SetColumn(portCol, 2);
        portCol.Children.Add(Label("Port"));
        portBox = Ui.Field();
        portCol.Children.Add(portBox);
        hostGrid.Children.Add(portCol);
        serverFields.Children.Add(hostGrid);
        pathLabel = Label("Share and folder");
        serverFields.Children.Add(pathLabel);
        pathBox = Ui.Field();
        serverFields.Children.Add(pathBox);
        fullForm.Children.Add(serverFields);

        keyPanel = new StackPanel();
        keyPanel.Children.Add(Label("Private key file (optional — ~/.ssh keys are tried automatically)"));
        var keyDock = new DockPanel();
        var browse = Ui.Dlg(Loc.T("Browse…"));
        browse.MinWidth = 0;
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            var opts = new FilePickerOpenOptions { Title = Loc.T("Choose a private key"), AllowMultiple = false };
            try { opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(System.IO.Path.Combine(Xdg.Home, ".ssh")); } catch { }
            var r = await StorageProvider.OpenFilePickerAsync(opts);
            if (r.Count > 0 && r[0].TryGetLocalPath() is { } p) keyBox.Text = p;
        };
        DockPanel.SetDock(browse, Dock.Right);
        keyDock.Children.Add(browse);
        keyBox = Ui.Field();
        keyDock.Children.Add(keyBox);
        keyPanel.Children.Add(keyDock);
        httpsCheck = Ui.Check(Loc.T("Use HTTPS"), true);
        httpsCheck.Margin = new Thickness(0, 14, 0, 0);

        // Unified Cloud (rclone) tab
        BuildCloudPanel();
        fullForm.Children.Add(cloudPanel);
        root.Children.Add(fullForm);

        userPanel = new StackPanel();
        userPanel.Children.Add(Label("Username (optional)"));
        userBox = Ui.Field();
        userPanel.Children.Add(userBox);
        root.Children.Add(userPanel);
        root.Children.Add(keyPanel);
        root.Children.Add(httpsCheck);

        passwordPanel = new StackPanel();
        pwLabel = Label("Password (not saved)");
        passwordPanel.Children.Add(pwLabel);
        pwBox = Ui.Field();
        pwBox.PasswordChar = '•';
        passwordPanel.Children.Add(pwBox);
        root.Children.Add(passwordPanel);

        savePanel = new StackPanel();
        savePanel.Children.Add(Label("Name in sidebar (optional)"));
        nameBox = Ui.Field();
        savePanel.Children.Add(nameBox);
        saveCheck = Ui.Check(Loc.T("Save to the Network section"), true);
        saveCheck.Margin = new Thickness(0, 10, 0, 0);
        savePanel.Children.Add(saveCheck);
        root.Children.Add(savePanel);

        noticeText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        root.Children.Add(noticeText);
        errorText = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#F38BA8")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        root.Children.Add(errorText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Spacing = 10 };
        var cancel = Ui.Dlg(Loc.T("Cancel"));
        cancel.Click += (_, _) => Close(false);
        okBtn = Ui.Dlg(Loc.T("Connect"), true);
        okBtn.Click += (_, _) => Ok();
        buttons.Children.Add(cancel);
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);
        SetBody(root);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(false); e.Handled = true; }
            else if (e.Key == Key.Enter && okBtn.IsEnabled) { Ok(); e.Handled = true; }
        };
    }

    void BuildCloudPanel()
    {
        var inner = new StackPanel { Spacing = 10 };

        // 1. Missing prerequisites card (only shown when rclone or FUSE is missing)
        var prereqStack = new StackPanel { Spacing = 8 };
        prereqStack.Children.Add(new TextBlock { Text = Loc.T("Needs two free tools: rclone (connects to the cloud) and FUSE (makes it appear as a folder; install fuse3)."), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
        prereqDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        prereqStack.Children.Add(prereqDetail);
        var prereqCmd = MakeCommandBox();
        prereqCmdText = prereqCmd.Text;
        prereqCopyBtn = prereqCmd.Copy;
        prereqStack.Children.Add(prereqCmd.Box);
        var prereqBtns = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        prereqInstallBtn = Ui.Dlg(Loc.T("Install in terminal"));
        prereqInstallBtn.Click += (_, _) => LaunchInstallTerminal();
        rcloneGetBtn = Ui.Dlg(Loc.T("Get rclone"));
        rcloneGetBtn.Click += (_, _) => AppInfo.OpenUrl("https://rclone.org/install/");
        fuseGetBtn = Ui.Dlg(Loc.T("About FUSE"));
        fuseGetBtn.Click += (_, _) => AppInfo.OpenUrl("https://github.com/libfuse/libfuse");
        var prereqRecheck = Ui.Dlg(Loc.T("Check again"));
        prereqRecheck.Click += (_, _) => RefreshCloud();
        prereqBtns.Children.Add(prereqInstallBtn);
        prereqBtns.Children.Add(rcloneGetBtn);
        prereqBtns.Children.Add(fuseGetBtn);
        prereqBtns.Children.Add(prereqRecheck);
        prereqStack.Children.Add(prereqBtns);
        prereqCard = Card(prereqStack);
        prereqCard.IsVisible = false;
        inner.Children.Add(prereqCard);

        // 2. Automatically detected desktop sync folders (pCloud, Dropbox, OneDrive, Nextcloud, ...)
        var syncStack = new StackPanel { Spacing = 6 };
        var syncHead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        syncHead.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)), VerticalAlignment = VerticalAlignment.Center });
        syncHead.Children.Add(new TextBlock { Text = Loc.T("Automatically detected sync folders (already in Network)"), FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
        syncStack.Children.Add(syncHead);
        localSyncRows = new StackPanel { Spacing = 4 };
        syncStack.Children.Add(localSyncRows);
        localSyncCard = Card(syncStack);
        localSyncCard.IsVisible = false;
        inner.Children.Add(localSyncCard);

        // 3. Mode switcher inside rclone tab
        rbModeConfigured = Ui.Seg(Loc.T("Configured services"), "rcloneMode", true);
        rbModeAdd = Ui.Seg(Loc.T("Add service"), "rcloneMode");
        rbModeConfigured.IsCheckedChanged += (_, _) => { if (rbModeConfigured.IsChecked == true && cloudMode != "configured") { cloudMode = "configured"; UpdateCloudMode(); } };
        rbModeAdd.IsCheckedChanged += (_, _) => { if (rbModeAdd.IsChecked == true && cloudMode != "add") { cloudMode = "add"; UpdateCloudMode(); } };
        var modeBar = Ui.SegBar(rbModeConfigured, rbModeAdd);
        inner.Children.Add(modeBar);

        // 4A. Configured remotes panel
        configuredPanel = new StackPanel { Spacing = 8 };
        var cfgStack = new StackPanel { Spacing = 6 };
        configuredPicker = new StackPanel { Spacing = 4 };
        configuredPicker.Children.Add(Label("Configured rclone remote", 0));
        configuredBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        configuredBox.SelectionChanged += (_, _) => UpdateConfiguredStatus();
        configuredPicker.Children.Add(configuredBox);
        configuredStatus = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        configuredPicker.Children.Add(configuredStatus);
        cfgStack.Children.Add(configuredPicker);

        configuredEmpty = new StackPanel { Spacing = 6, IsVisible = false };
        configuredEmpty.Children.Add(new TextBlock { Text = Loc.T("No rclone services configured yet."), FontWeight = FontWeight.SemiBold });
        configuredEmpty.Children.Add(new TextBlock { Text = Loc.T("Switch to “Add service” to connect Google Drive, Dropbox, OneDrive, pCloud, MEGA, Proton Drive and more."), FontSize = 12, TextWrapping = TextWrapping.Wrap }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        var goAddBtn = Ui.Dlg(Loc.T("Add service"));
        goAddBtn.HorizontalAlignment = HorizontalAlignment.Left;
        goAddBtn.Click += (_, _) => rbModeAdd.IsChecked = true;
        configuredEmpty.Children.Add(goAddBtn);
        cfgStack.Children.Add(configuredEmpty);

        var cfgBtns = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var refreshBtn = Ui.Dlg(Loc.T("Refresh"));
        refreshBtn.Click += (_, _) => RefreshCloud();
        var configTermBtn = Ui.Dlg(Loc.T("rclone config (terminal)"));
        configTermBtn.Click += (_, _) => LaunchInteractiveConfig();
        deleteRemoteBtn = Ui.Dlg(Loc.T("Delete service…"));
        deleteRemoteBtn.Foreground = new SolidColorBrush(Color.Parse("#F38BA8"));
        deleteRemoteBtn.Click += async (_, _) => await DeleteSelectedRemote();
        cfgBtns.Children.Add(refreshBtn);
        cfgBtns.Children.Add(configTermBtn);
        cfgBtns.Children.Add(deleteRemoteBtn);
        cfgStack.Children.Add(cfgBtns);
        configuredPanel.Children.Add(Card(cfgStack));
        inner.Children.Add(configuredPanel);

        // 4B. Add new service panel
        addPanel = new StackPanel { Spacing = 6, IsVisible = false };
        var selGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,195"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        var provLbl = Label("Cloud service", 0);
        provLbl.VerticalAlignment = VerticalAlignment.Bottom;
        var nameLbl = Label("Profile name", 0);
        nameLbl.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(nameLbl, 2);
        selGrid.Children.Add(provLbl);
        selGrid.Children.Add(nameLbl);

        providerBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36, VerticalContentAlignment = VerticalAlignment.Center };
        providerBox.SelectionChanged += (_, _) => { if (!suppressProfileText) profileNameEdited = false; UpdateProviderGuide(); };
        Grid.SetRow(providerBox, 1);
        selGrid.Children.Add(providerBox);

        profileNameBox = Ui.Field();
        profileNameBox.Height = 36;
        profileNameBox.VerticalContentAlignment = VerticalAlignment.Center;
        profileNameBox.TextChanged += (_, _) =>
        {
            if (!suppressProfileText) profileNameEdited = true;
            UpdateCommandTexts();
        };
        Grid.SetRow(profileNameBox, 1);
        Grid.SetColumn(profileNameBox, 2);
        selGrid.Children.Add(profileNameBox);
        addPanel.Children.Add(selGrid);

        showAllBackendsCheck = Ui.Check(Loc.T("Show all rclone backends"), false);
        showAllBackendsCheck.IsCheckedChanged += (_, _) => PopulateProviders();
        addPanel.Children.Add(showAllBackendsCheck);

        // Provider guide & Linux install card
        var guideStack = new StackPanel { Spacing = 6 };
        var guideHead = new DockPanel();
        guideBadgeText = new TextBlock { FontSize = 11, FontWeight = FontWeight.Medium }.Brush(TextBlock.ForegroundProperty, "AccentBrush");
        guideBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = guideBadgeText
        }.Brush(Border.BackgroundProperty, "AccentSoftBrush");
        DockPanel.SetDock(guideBadge, Dock.Right);
        guideHead.Children.Add(guideBadge);
        guideTitle = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        guideHead.Children.Add(guideTitle);
        guideStack.Children.Add(guideHead);

        // Matching local sync folder notice (e.g. pCloud -> ~/pCloudDrive)
        var syncNoticeDock = new DockPanel();
        guideSyncOpenBtn = Ui.Dlg(Loc.T("Open"));
        guideSyncOpenBtn.MinWidth = 0;
        guideSyncOpenBtn.Padding = new Thickness(10, 3);
        guideSyncOpenBtn.FontSize = 12;
        guideSyncOpenBtn.Margin = new Thickness(8, 0, 0, 0);
        guideSyncOpenBtn.Click += (_, _) => { if (matchedSyncPath != null) { OpenPath = matchedSyncPath; Close(true); } };
        DockPanel.SetDock(guideSyncOpenBtn, Dock.Right);
        syncNoticeDock.Children.Add(guideSyncOpenBtn);
        guideSyncText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)) };
        syncNoticeDock.Children.Add(guideSyncText);
        guideSyncBanner = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x4A, 0xDE, 0x80)),
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0x4A, 0xDE, 0x80)),
            Padding = new Thickness(10, 6),
            Child = syncNoticeDock,
            IsVisible = false
        };
        guideStack.Children.Add(guideSyncBanner);

        guideSummary = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        guideStack.Children.Add(guideSummary);
        guideSteps = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 16.5 }.Brush(TextBlock.ForegroundProperty, "TextBrush");
        guideStack.Children.Add(guideSteps);

        // Setup command box
        guideStack.Children.Add(Label("Setup command", 0));
        var setupCmd = MakeCommandBox();
        setupCmdBox = setupCmd.Box;
        setupCmdText = setupCmd.Text;
        setupCopyBtn = setupCmd.Copy;
        guideStack.Children.Add(setupCmdBox);

        // Optional desktop app install command box (e.g. pCloud AppImage / OneDrive client)
        appCmdPanel = new StackPanel { Spacing = 2, IsVisible = false };
        appCmdLabel = Label("Install command", 0);
        appCmdPanel.Children.Add(appCmdLabel);
        var appCmd = MakeCommandBox();
        appCmdBox = appCmd.Box;
        appCmdText = appCmd.Text;
        appCopyBtn = appCmd.Copy;
        appCmdPanel.Children.Add(appCmdBox);
        guideStack.Children.Add(appCmdPanel);

        // Actions row
        var guideBtns = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        setupTermBtn = Ui.Dlg(Loc.T("Set up in terminal"));
        setupTermBtn.Click += (_, _) => LaunchSetupTerminal(SelectedProvider, (profileNameBox.Text ?? "").Trim());
        guideDownloadBtn = Ui.Dlg(Loc.T("Get Linux app"));
        guideDownloadBtn.Click += (_, _) => { if (SelectedProvider.DownloadUrl != null) AppInfo.OpenUrl(SelectedProvider.DownloadUrl); };
        guideConsoleBtn = Ui.Dlg(Loc.T("Google Cloud Console"));
        guideConsoleBtn.Click += (_, _) => { if (SelectedProvider.ConsoleUrl != null) AppInfo.OpenUrl(SelectedProvider.ConsoleUrl); };
        guideDocsBtn = Ui.Dlg(Loc.T("rclone docs"));
        guideDocsBtn.Click += (_, _) => AppInfo.OpenUrl(SelectedProvider.DocsUrl);
        var addRecheckBtn = Ui.Dlg(Loc.T("Check again"));
        addRecheckBtn.Click += (_, _) => RefreshCloud();
        foreach (var b in new[] { setupTermBtn, guideDownloadBtn, guideConsoleBtn, guideDocsBtn, addRecheckBtn })
        {
            b.MinWidth = 0;
            b.Padding = new Thickness(12, 6);
            guideBtns.Children.Add(b);
        }
        guideStack.Children.Add(guideBtns);

        addPanel.Children.Add(Card(guideStack));
        inner.Children.Add(addPanel);

        var scroll = new ScrollViewer
        {
            MaxHeight = 640,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 4, 2),
            Content = inner
        };
        cloudPanel = new StackPanel { IsVisible = false, Margin = new Thickness(0, 10, 0, 0), Children = { scroll } };
        PopulateProviders();
    }

    void PopulateProviders()
    {
        var currentType = (providerBox.SelectedItem as ProviderChoice)?.Provider.Type;
        var items = CloudProviders.Curated.Select(p => new ProviderChoice(p)).ToList();
        if (showAllBackendsCheck?.IsChecked == true && allBackends.Count > 0)
        {
            var curatedTypes = new HashSet<string>(CloudProviders.Curated.Select(p => p.Type), StringComparer.OrdinalIgnoreCase);
            foreach (var b in allBackends.Where(b => !curatedTypes.Contains(b.Type)))
                items.Add(new ProviderChoice(CloudProviders.ForBackend(b.Type, b.Description)));
        }
        suppressProfileText = true;
        providerBox.ItemsSource = items;
        providerBox.SelectedItem = items.FirstOrDefault(i => i.Provider.Type.Equals(currentType, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        suppressProfileText = false;
        UpdateProviderGuide();
    }

    void Proto_Changed()
    {
        if (hostBox == null || passwordOnly) return;
        var p = Proto;
        serverFields.IsVisible = !IsCloud;
        userPanel.IsVisible = !IsCloud;
        cloudPanel.IsVisible = IsCloud;
        errorText.IsVisible = false;
        noticeText.IsVisible = false;
        if (IsCloud)
        {
            passwordPanel.IsVisible = false;
            keyPanel.IsVisible = false;
            httpsCheck.IsVisible = false;
            protoHint.Text = Loc.T("Cloud services connected through rclone. Existing local sync folders (such as pCloud, Dropbox or OneDrive) continue to appear automatically under Network.");
            RefreshCloud();
            return;
        }
        cloudRequest++;
        okBtn.Content = editingEntry != null ? Loc.T("Save and connect") : Loc.T("Connect");
        okBtn.IsEnabled = true;
        ToolTip.SetTip(okBtn, null);
        keyPanel.IsVisible = p == "sftp";
        passwordPanel.IsVisible = true;
        httpsCheck.IsVisible = p == "webdav";
        pwLabel.Text = Loc.T(p == "smb" ? "Password (saved in the system keyring)" : "Password (not saved)");
        pathLabel.Text = Loc.T(p switch { "smb" => "Share and folder (e.g. media/movies)", "sftp" => "Folder (blank = home folder)", _ => "Path on server (optional)" });
        protoHint.Text = Loc.T(p switch
        {
            "smb" => "Windows file shares, Samba and most NAS boxes, opened through GVfs like in your file manager. Leave the password empty for guest shares.",
            "sftp" => "Any server you can SSH into. Orbit checks the server's identity the first time and warns you if it ever changes.",
            _ => "WebDAV folders such as Nextcloud, ownCloud or a NAS, opened through GVfs."
        });
    }

    void RefreshCloud(bool selectNewFromTerminal = false)
    {
        // Always refresh automatically detected local sync folders (pCloud, Dropbox, OneDrive, etc.)
        detectedSync = CloudFolders.Detect();
        localSyncRows.Children.Clear();
        foreach (var c in detectedSync)
        {
            var path = c.Path;
            var dock = new DockPanel();
            var openBtn = Ui.Dlg(Loc.T("Open"));
            openBtn.MinWidth = 0;
            openBtn.Padding = new Thickness(10, 3);
            openBtn.FontSize = 12;
            openBtn.Margin = new Thickness(8, 0, 0, 0);
            openBtn.Click += (_, _) => { OpenPath = path; Close(true); };
            DockPanel.SetDock(openBtn, Dock.Right);
            dock.Children.Add(openBtn);
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeight.Medium, FontSize = 12.5 });
            text.Children.Add(new TextBlock { Text = c.Path, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
            dock.Children.Add(text);
            localSyncRows.Children.Add(dock);
        }
        localSyncCard.IsVisible = detectedSync.Count > 0;

        var rclone = CloudMount.FindRclone();
        rcloneAvailable = rclone != null;
        fuseAvailable = CloudMount.FuseInstalled();
        prereqCard.IsVisible = !rcloneAvailable || !fuseAvailable;
        if (prereqCard.IsVisible)
        {
            prereqDetail.Text = Loc.T(!rcloneAvailable && !fuseAvailable ? "Neither is installed yet." : !rcloneAvailable ? "rclone isn't installed yet." : "FUSE isn't installed yet.");
            var installCmd = CloudProviders.ToolsInstallCmd(!rcloneAvailable, !fuseAvailable);
            prereqCmdText.Text = installCmd ?? "https://rclone.org/install/";
            prereqInstallBtn.IsVisible = installCmd != null;
            prereqCopyBtn.IsVisible = true;
            rcloneGetBtn.IsVisible = !rcloneAvailable;
            fuseGetBtn.IsVisible = !fuseAvailable;
        }

        UpdateProviderGuide();
        int request = ++cloudRequest;
        if (!rcloneAvailable)
        {
            remotes.Clear();
            ApplyRemotes(selectNewFromTerminal: false);
            UpdateCloudMode();
            return;
        }
        configuredBox.ItemsSource = null;
        if (deleteRemoteBtn != null) deleteRemoteBtn.IsEnabled = false;
        okBtn.IsEnabled = false;
        LoadCloudData(rclone, request, selectNewFromTerminal);
    }

    async void LoadCloudData(string rclone, int request, bool selectNewFromTerminal)
    {
        CloudRemote[] loaded;
        CloudBackendInfo[] backends;
        try
        {
            var rTask = CloudMount.ListRemotesAsync(rclone);
            var bTask = allBackends.Count == 0 ? CloudMount.ListBackendsAsync(rclone) : Task.FromResult(allBackends.ToArray());
            await Task.WhenAll(rTask, bTask);
            loaded = await rTask;
            backends = await bTask;
        }
        catch
        {
            if (request != cloudRequest) return;
            ShowError(Loc.T("Could not read rclone remotes. Use Check again to retry."));
            UpdateCloudMode();
            return;
        }
        if (request != cloudRequest) return;
        remotes = loaded.ToList();
        if (backends.Length > 0) allBackends = backends.ToList();
        if (showAllBackendsCheck.IsChecked == true) PopulateProviders();
        errorText.IsVisible = false;
        ApplyRemotes(selectNewFromTerminal);
    }

    void ApplyRemotes(bool selectNewFromTerminal)
    {
        var choices = remotes.Select(r => new RemoteChoice(r)).ToList();
        var previousName = selectedRemoteName ?? SelectedRemote?.Name;

        // If user just returned from terminal setup, detect any newly added remote automatically
        CloudRemote newlyAdded = null;
        if (selectNewFromTerminal && remotesBeforeTerminal != null)
        {
            newlyAdded = remotes.FirstOrDefault(r => !remotesBeforeTerminal.Contains(r.Name));
            if (newlyAdded != null)
            {
                launchedTerminalSetup = false;
                remotesBeforeTerminal = null;
                previousName = newlyAdded.Name;
                cloudMode = "configured";
                rbModeConfigured.IsChecked = true;
                ShowNotice(Loc.T("New remote detected: {Name}").Replace("{Name}", newlyAdded.Name));
            }
        }

        configuredBox.ItemsSource = choices;
        if (choices.Count > 0)
        {
            configuredBox.SelectedItem = choices.FirstOrDefault(c => c.Remote.Name.Equals(previousName, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        }
        configuredPicker.IsVisible = choices.Count > 0;
        configuredEmpty.IsVisible = choices.Count == 0;
        rbModeConfigured.Content = choices.Count > 0
            ? Loc.T("Configured services ({Count})").Replace("{Count}", choices.Count.ToString())
            : Loc.T("Configured services");

        // Auto-pick Add mode when there are zero remotes and we're not editing
        if (editingEntry == null && choices.Count == 0 && cloudMode == "configured" && !selectNewFromTerminal)
        {
            cloudMode = "add";
            rbModeAdd.IsChecked = true;
        }
        if (!profileNameEdited)
        {
            suppressProfileText = true;
            profileNameBox.Text = CloudProviders.NextFreeProfile(SelectedProvider.DefaultProfile, remotes);
            suppressProfileText = false;
        }
        UpdateConfiguredStatus();
        UpdateProviderGuide();
        UpdateCloudMode();
    }

    void UpdateConfiguredStatus()
    {
        var sel = SelectedRemote;
        if (deleteRemoteBtn != null) deleteRemoteBtn.IsEnabled = rcloneAvailable && sel != null;
        if (sel == null) { configuredStatus.Text = ""; return; }
        var mounted = CloudMount.MountedPath(sel.Name);
        configuredStatus.Text = mounted != null
            ? Loc.T("Mounted at {Path}").Replace("{Path}", mounted)
            : Loc.T("Will be mounted as a folder when opened (while Orbit runs).");
    }

    async Task DeleteSelectedRemote()
    {
        var sel = SelectedRemote;
        var rclone = CloudMount.FindRclone();
        if (sel == null || rclone == null) return;
        var msg = Loc.T("This will unmount “{Name}”, permanently delete it from rclone (including its saved token), and remove any matching entry from the Network sidebar. Your cloud files themselves are NOT deleted.")
            .Replace("{Name}", sel.Name);
        if (!await Dialog.Ask(this, Loc.T("Delete rclone service?"), msg, Loc.T("Delete"), Loc.T("Cancel"), warning: true, yesIsDefault: false))
            return;
        deleteRemoteBtn.IsEnabled = false;
        var err = await CloudMount.DeleteRemoteAsync(rclone, sel.Name);
        if (err != null)
        {
            deleteRemoteBtn.IsEnabled = true;
            ShowError(Loc.T("Could not delete “{Name}”: {Error}").Replace("{Name}", sel.Name).Replace("{Error}", err));
            return;
        }
        DeletedRemotes.Add(sel.Name);
        OnRemoteDeleted?.Invoke(sel.Name);
        if (string.Equals(selectedRemoteName, sel.Name, StringComparison.OrdinalIgnoreCase))
            selectedRemoteName = null;
        ShowNotice(Loc.T("Service “{Name}” was deleted.").Replace("{Name}", sel.Name));
        RefreshCloud();
    }

    void UpdateProviderGuide()
    {
        if (providerBox == null || guideTitle == null) return;
        var p = SelectedProvider;
        if (!profileNameEdited)
        {
            suppressProfileText = true;
            profileNameBox.Text = CloudProviders.NextFreeProfile(p.DefaultProfile, remotes);
            suppressProfileText = false;
        }
        guideTitle.Text = Loc.T(p.Name);
        guideBadgeText.Text = p.Auth switch
        {
            CloudAuthKind.BrowserOAuth => Loc.T("Browser login"),
            CloudAuthKind.OAuthWithClientIdHint => Loc.T("Browser login · Client ID recommended"),
            _ => Loc.T("Interactive (terminal)")
        };
        guideSummary.Text = Loc.T(p.Summary);
        guideSteps.Text = Loc.T(p.Steps);

        // Show green notice if matching local desktop sync folder already exists (e.g. pCloud -> ~/pCloudDrive)
        var match = p.SyncMatch.Length > 0
            ? detectedSync.FirstOrDefault(c => p.SyncMatch.Any(m => c.Name.Contains(m, StringComparison.OrdinalIgnoreCase)))
            : null;
        matchedSyncPath = match?.Path;
        guideSyncBanner.IsVisible = match != null;
        if (match != null)
            guideSyncText.Text = Loc.T("Local sync folder detected: {Path} — already shown under Network.").Replace("{Path}", match.Path);

        // Optional Linux desktop app install command (e.g. pCloud AppImage / OneDrive client)
        appCmdPanel.IsVisible = !string.IsNullOrWhiteSpace(p.DesktopInstallCmd);
        if (appCmdPanel.IsVisible)
        {
            appCmdLabel.Text = Loc.T(p.DesktopInstallHint ?? "Install command");
            appCmdText.Text = p.DesktopInstallCmd;
        }

        guideDownloadBtn.IsVisible = !string.IsNullOrWhiteSpace(p.DownloadUrl);
        if (guideDownloadBtn.IsVisible) guideDownloadBtn.Content = Loc.T(p.DownloadLabel ?? "Get Linux app");
        guideConsoleBtn.IsVisible = !string.IsNullOrWhiteSpace(p.ConsoleUrl);
        if (guideConsoleBtn.IsVisible) guideConsoleBtn.Content = Loc.T(p.ConsoleLabel ?? "Google Cloud Console");
        guideDocsBtn.IsVisible = !string.IsNullOrWhiteSpace(p.DocsUrl);
        setupTermBtn.IsVisible = p.Auth != CloudAuthKind.Interactive;
        setupTermBtn.IsEnabled = rcloneAvailable;
        UpdateCommandTexts();
        if (IsCloud) UpdateCloudMode();
    }

    void UpdateCommandTexts()
    {
        if (setupCmdText == null) return;
        var p = SelectedProvider;
        var name = string.IsNullOrWhiteSpace(profileNameBox.Text) ? p.DefaultProfile : profileNameBox.Text.Trim();
        setupCmdText.Text = p.Auth == CloudAuthKind.BrowserOAuth
            ? $"rclone config create {name} {p.Type}"
            : $"rclone config   # n → {name} → {p.Type}";
    }

    void UpdateCloudMode()
    {
        if (!IsCloud || passwordOnly) return;
        bool isAdd = cloudMode == "add";
        localSyncCard.IsVisible = !isAdd && detectedSync.Count > 0;
        configuredPanel.IsVisible = !isAdd;
        addPanel.IsVisible = isAdd;
        savePanel.IsVisible = true;
        errorText.IsVisible = false;

        bool toolsReady = rcloneAvailable && fuseAvailable;
        if (!isAdd)
        {
            okBtn.Content = editingEntry != null ? Loc.T("Save and connect") : Loc.T("Mount & open");
            okBtn.IsEnabled = toolsReady && SelectedRemote != null;
            ToolTip.SetTip(okBtn, toolsReady ? null : Loc.T("Install rclone and FUSE first"));
        }
        else
        {
            var p = SelectedProvider;
            if (p.Auth == CloudAuthKind.Interactive)
            {
                okBtn.Content = Loc.T("Set up in terminal");
                okBtn.IsEnabled = rcloneAvailable;
                ToolTip.SetTip(okBtn, rcloneAvailable ? null : Loc.T("Install rclone and FUSE first"));
            }
            else
            {
                okBtn.Content = Loc.T("Sign in & mount");
                okBtn.IsEnabled = toolsReady;
                ToolTip.SetTip(okBtn, toolsReady ? null : Loc.T("Install rclone and FUSE first"));
            }
        }
    }

    void LaunchInstallTerminal()
    {
        var cmd = CloudProviders.ToolsInstallCmd(!rcloneAvailable, !fuseAvailable);
        if (cmd == null) return;
        try
        {
            Shell.RunInTerminal("bash", "-c", $"{cmd}; echo ''; read -r -p 'Enter drücken zum Schließen… ' _");
            launchedTerminalSetup = true;
            remotesBeforeTerminal = new HashSet<string>(remotes.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            ShowNotice(Loc.T("Terminal opened — finish setup there and return to Orbit to refresh automatically."));
        }
        catch (Exception ex) { ShowError(Loc.T("Could not launch a terminal window: {Error}").Replace("{Error}", ex.Message)); }
    }

    void LaunchInteractiveConfig()
    {
        var rclone = CloudMount.FindRclone();
        if (rclone == null) return;
        try
        {
            remotesBeforeTerminal = new HashSet<string>(remotes.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            launchedTerminalSetup = true;
            Shell.RunInTerminal("bash", "-c", "\"$1\" config; echo ''; read -r -p 'Enter drücken zum Schließen… ' _", "_", rclone);
            ShowNotice(Loc.T("Terminal opened — finish setup there and return to Orbit to refresh automatically."));
        }
        catch (Exception ex) { ShowError(Loc.T("Could not launch a terminal window: {Error}").Replace("{Error}", ex.Message)); }
    }

    void LaunchSetupTerminal(CloudProvider provider, string rawName)
    {
        var rclone = CloudMount.FindRclone();
        if (rclone == null) { ShowError(Loc.T("Install rclone and FUSE first")); return; }
        var name = string.IsNullOrWhiteSpace(rawName) ? provider.DefaultProfile : rawName.Trim();
        if (!ProfileNameRx.IsMatch(name))
        {
            ShowError(Loc.T("Enter a profile name (letters, digits, -, _, . only)."));
            return;
        }
        try
        {
            remotesBeforeTerminal = new HashSet<string>(remotes.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            launchedTerminalSetup = true;
            string script = provider.Auth == CloudAuthKind.BrowserOAuth
                ? "echo \"Orbit rclone setup: $2 ($3)\"; echo \"\"; \"$1\" config create \"$2\" \"$3\"; echo \"\"; read -r -p 'Enter drücken zum Schließen… ' _"
                : "echo \"Orbit rclone setup\"; echo \"  1) n  (new remote)\"; echo \"  2) name:    $2\"; echo \"  3) storage: $3\"; echo \"\"; \"$1\" config; echo \"\"; read -r -p 'Enter drücken zum Schließen… ' _";
            Shell.RunInTerminal("bash", "-c", script, "_", rclone, name, provider.Type);
            ShowNotice(Loc.T("Terminal opened — finish setup there and return to Orbit to refresh automatically."));
        }
        catch (Exception ex) { ShowError(Loc.T("Could not launch a terminal window: {Error}").Replace("{Error}", ex.Message)); }
    }

    void Ok()
    {
        Password = string.IsNullOrEmpty(pwBox.Text) ? null : pwBox.Text;
        UserName = string.IsNullOrWhiteSpace(userBox.Text) ? null : userBox.Text.Trim();
        if (passwordOnly)
        {
            if (userPanel.IsVisible && string.IsNullOrWhiteSpace(UserName))
            {
                ShowError(Loc.T("Enter your user name on the server."));
                return;
            }
            Password ??= "";
            Close(true);
            return;
        }

        if (IsCloud)
        {
            if (cloudMode == "configured")
            {
                var sel = SelectedRemote;
                if (sel == null) { ShowError(Loc.T("No rclone services configured yet.")); return; }
                Result = new ServerEntry
                {
                    Protocol = CloudProviders.ProtocolForType(sel.Type),
                    RemoteType = sel.Type,
                    Host = sel.Name,
                    Name = string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim()
                };
                Save = saveCheck.IsChecked == true;
                Close(true);
                return;
            }

            // Add service mode
            var provider = SelectedProvider;
            var profile = (profileNameBox.Text ?? "").Trim();
            if (!ProfileNameRx.IsMatch(profile))
            {
                ShowError(Loc.T("Enter a profile name (letters, digits, -, _, . only)."));
                return;
            }
            if (remotes.Any(r => r.Name.Equals(profile, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError(Loc.T("A remote named “{Name}” already exists. Switch to Configured services to mount it, or choose another name.").Replace("{Name}", profile));
                return;
            }
            if (provider.Auth == CloudAuthKind.Interactive)
            {
                LaunchSetupTerminal(provider, profile);
                return;
            }
            Result = new ServerEntry
            {
                Protocol = CloudProviders.ProtocolForType(provider.Type),
                RemoteType = provider.Type,
                Host = profile,
                Name = string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim()
            };
            Save = saveCheck.IsChecked == true;
            Close(true);
            return;
        }

        var host = (hostBox.Text ?? "").Trim();
        var proto = Proto;
        bool https = httpsCheck.IsChecked == true;
        foreach (var (prefix, kind, secure) in new[]
                 {
                     ("smb://", "smb", false), ("sftp://", "sftp", false), ("ssh://", "sftp", false),
                     ("https://", "webdav", true), ("http://", "webdav", false),
                     ("davs://", "webdav", true), ("dav://", "webdav", false)
                 })
            if (host.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                host = host[prefix.Length..];
                proto = kind;
                if (kind == "webdav") https = secure;
                break;
            }
        if (host.StartsWith(@"\\")) proto = "smb";
        host = host.TrimStart('\\', '/');
        string extraPath = null;
        int slash = host.IndexOfAny(new[] { '/', '\\' });
        if (slash > 0) { extraPath = host[(slash + 1)..]; host = host[..slash]; }
        string user = (userBox.Text ?? "").Trim();
        int at = host.LastIndexOf('@');
        if (at > 0) { if (user.Length == 0) user = host[..at]; host = host[(at + 1)..]; }
        int port = 0;
        int colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host[(colon + 1)..], out var hp)) { port = hp; host = host[..colon]; }

        if (host.Length == 0) { ShowError(Loc.T("Enter the server's name or IP address.")); return; }
        var portText = (portBox.Text ?? "").Trim();
        if (portText.Length > 0 && (!int.TryParse(portText, out port) || port <= 0 || port > 65535))
        {
            ShowError(Loc.T("The port must be a number between 1 and 65535."));
            return;
        }
        if (proto == "smb" && port == 22)
        {
            proto = "sftp";
            port = 0;
        }
        var path = (pathBox.Text ?? "").Trim();
        if (path.Length == 0 && extraPath != null) path = extraPath.Replace('\\', '/');
        if (proto == "smb" && path.Trim('/', '\\').Length == 0)
        {
            ShowError(Loc.T("Enter the share name, e.g. \"public\" or \"media/movies\"."));
            return;
        }

        Result = new ServerEntry
        {
            Protocol = proto,
            Host = host,
            Port = port,
            User = user,
            Path = path,
            Https = https,
            KeyFile = string.IsNullOrWhiteSpace(keyBox.Text) ? null : keyBox.Text.Trim(),
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim()
        };
        Save = saveCheck.IsChecked == true;
        Close(true);
    }

    void ShowNotice(string msg)
    {
        errorText.IsVisible = false;
        noticeText.Text = msg;
        noticeText.IsVisible = true;
    }

    void ShowError(string msg)
    {
        noticeText.IsVisible = false;
        errorText.Text = msg;
        errorText.IsVisible = true;
    }
}
