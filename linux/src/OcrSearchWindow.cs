using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>100% offline PDF text &amp; Tesseract OCR search window.</summary>
public sealed class OcrSearchWindow : OrbitWindow
{
    readonly MainWindow main;
    readonly TextBox searchBox;
    readonly TextBlock statusText, langHint;
    readonly ProgressBar progressBar;
    readonly Button scanHereBtn, scanStdBtn, stopBtn, clearBtn;
    readonly StackPanel resultsHost;
    readonly string folder;
    CancellationTokenSource scanCts;
    bool scanning;

    public OcrSearchWindow(MainWindow main, string currentFolder, string initialQuery = "")
    {
        this.main = main;
        folder = currentFolder;
        Title = Loc.T("Offline Text / OCR Search");
        Width = 820;
        Height = 580;
        MinWidth = 600;
        MinHeight = 400;
        CanResize = true;
        ShowInTaskbar = true;

        var root = new DockPanel();
        var tb = Ui.TitleBar(this, "\ue721", Loc.T("Offline Text / OCR Search"), out _, out _, Close);
        DockPanel.SetDock(tb, Dock.Top);
        root.Children.Add(tb);
        var l1 = Ui.Line();
        DockPanel.SetDock(l1, Dock.Top);
        root.Children.Add(l1);

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(18, 12, 18, 10) };
        searchBox = new TextBox
        {
            Text = initialQuery ?? "",
            PlaceholderText = Loc.T("Search inside indexed PDFs and screenshots…"),
            Classes = { "field", "input" },
            FontSize = 14,
        };
        searchBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) RunSearch(); };
        top.Children.Add(searchBox);

        var tools = OcrIndex.DetectTools();
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        scanHereBtn = Ui.Dlg(Loc.T("Scan current folder")); scanHereBtn.MinWidth = 0; scanHereBtn.Padding = new Thickness(12, 5);
        scanHereBtn.Click += (_, _) => StartScan(new[] { folder });
        scanStdBtn = Ui.Dlg(Loc.T("Scan Docs / Downloads / Pictures"), primary: true); scanStdBtn.MinWidth = 0; scanStdBtn.Padding = new Thickness(12, 5);
        scanStdBtn.Click += (_, _) => StartScan(new[]
        {
            Xdg.UserDir("DOCUMENTS", "Documents"),
            Xdg.UserDir("DOWNLOAD", "Downloads"),
            Xdg.UserDir("PICTURES", "Pictures"),
        });
        stopBtn = Ui.Dlg(Loc.T("Stop")); stopBtn.MinWidth = 0; stopBtn.Padding = new Thickness(12, 5); stopBtn.IsVisible = false;
        stopBtn.Click += (_, _) => scanCts?.Cancel();
        clearBtn = Ui.Dlg(Loc.T("Clear index")); clearBtn.MinWidth = 0; clearBtn.Padding = new Thickness(12, 5);
        clearBtn.Click += (_, _) => { OcrIndex.Clear(); UpdateStatus(); RunSearch(); };
        btns.Children.Add(scanStdBtn);
        btns.Children.Add(scanHereBtn);
        btns.Children.Add(stopBtn);
        btns.Children.Add(clearBtn);
        top.Children.Add(btns);

        progressBar = new ProgressBar { Height = 4, CornerRadius = new CornerRadius(2), Minimum = 0, Maximum = 100, IsVisible = false }
            .Brush(ProgressBar.ForegroundProperty, "AccentGradientBrush")
            .Brush(ProgressBar.BackgroundProperty, "TrackBrush");
        top.Children.Add(progressBar);

        statusText = Ui.Sub("");
        top.Children.Add(statusText);

        langHint = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#E5A000")), IsVisible = false };
        if (tools.Tesseract == null)
        {
            langHint.Text = Loc.T("Tesseract is not installed — PDF text works via pdftotext, image OCR needs tesseract.");
            langHint.IsVisible = true;
        }
        else if (!tools.Languages.Contains("deu", StringComparer.OrdinalIgnoreCase) && !tools.Languages.Contains("eng", StringComparer.OrdinalIgnoreCase))
        {
            langHint.Text = string.Format(Loc.T("Tesseract languages installed: {0}. For German/English screenshot OCR install tesseract-data-deu and tesseract-data-eng."),
                tools.Languages.Length == 0 ? "none" : string.Join(", ", tools.Languages));
            langHint.IsVisible = true;
        }
        top.Children.Add(langHint);

        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var l2 = Ui.Line();
        DockPanel.SetDock(l2, Dock.Top);
        root.Children.Add(l2);

        resultsHost = new StackPanel { Spacing = 8, Margin = new Thickness(18, 12, 18, 14) };
        root.Children.Add(new ScrollViewer { Content = resultsHost });

        SetBody(root);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        EventHandler closeWithOrbit = (_, _) => Close();
        main.Closed += closeWithOrbit;
        Closed += (_, _) =>
        {
            main.Closed -= closeWithOrbit;
            if (!scanning) return;
            scanCts?.Cancel();
            OcrIndex.Save(); // Orbit itself may be closing, before the scan gets to it
        };
        UpdateStatus();
        RunSearch();
        Opened += (_, _) => searchBox.Focus();
    }

    void UpdateStatus(string extra = null)
    {
        int n = OcrIndex.Count;
        statusText.Text = extra ?? string.Format(Loc.T("{0:N0} documents / images indexed locally (100% offline)"), n);
    }

    async void StartScan(IEnumerable<string> folders)
    {
        if (scanning) return;
        scanning = true;
        scanCts = new CancellationTokenSource();
        var ct = scanCts.Token;
        scanHereBtn.IsEnabled = false;
        scanStdBtn.IsEnabled = false;
        clearBtn.IsEnabled = false;
        stopBtn.IsVisible = true;
        progressBar.IsVisible = true;
        progressBar.Value = 0;
        var list = folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)).ToList();
        var activity = main.BeginFileActivity(Loc.T("Indexing PDFs & OCR…"), string.Join(" · ", list.Select(MainWindow.Display)), changesFiles: false);
        activity.SetCancel(() => scanCts?.Cancel());
        try
        {
            int added = await Task.Run(() => OcrIndex.ScanFolders(list, ct, (name, idx, total) =>
                Dispatcher.UIThread.Post(() =>
                {
                    double pct = total > 0 ? 100.0 * idx / total : 0;
                    progressBar.Value = pct;
                    UpdateStatus(string.Format(Loc.T("Indexing {0}/{1}: {2}"), idx, total, name));
                    activity.Report(pct);
                })), ct);
            activity.Finish(Loc.T("Completed"));
            UpdateStatus(string.Format(Loc.T("Done — {0} new/updated · {1:N0} total indexed"), added, OcrIndex.Count));
            RunSearch();
        }
        catch (OperationCanceledException)
        {
            activity.Finish(Loc.T("Cancelled"), cancelled: true);
            UpdateStatus(Loc.T("Cancelled"));
        }
        catch (Exception ex)
        {
            activity.Finish(Loc.T("Failed"), ex.Message, isError: true);
            UpdateStatus(ex.Message);
        }
        finally
        {
            scanning = false;
            scanHereBtn.IsEnabled = true;
            scanStdBtn.IsEnabled = true;
            clearBtn.IsEnabled = true;
            stopBtn.IsVisible = false;
            progressBar.IsVisible = false;
            scanCts?.Dispose();
            scanCts = null;
        }
    }

    void RunSearch()
    {
        resultsHost.Children.Clear();
        var q = (searchBox.Text ?? "").Trim();
        if (q.Length == 0)
        {
            resultsHost.Children.Add(Ui.Sub(Loc.T("Type words that appear inside a PDF or screenshot. Runs 100% offline against the local index.")));
            return;
        }
        var hits = OcrIndex.Search(q);
        if (hits.Count == 0)
        {
            resultsHost.Children.Add(Ui.Sub(Loc.T("No indexed PDF or screenshot matches this text.")));
            return;
        }
        foreach (var h in hits)
        {
            var body = new StackPanel { Spacing = 4 };
            var hdr = new DockPanel();
            var badge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = h.Kind, FontSize = 10.5, FontWeight = FontWeight.SemiBold }.Brush(TextBlock.ForegroundProperty, "AccentBrush"),
            }.Brush(Border.BackgroundProperty, "HoverBg");
            DockPanel.SetDock(badge, Dock.Right);
            hdr.Children.Add(badge);
            var openBtn = new Button
            {
                Classes = { "crumb" },
                Content = new TextBlock { Text = h.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0, 1),
            };
            var path = h.Path;
            openBtn.Click += (_, _) => main.ShowInOrbit(path);
            hdr.Children.Add(openBtn);
            body.Children.Add(hdr);
            body.Children.Add(Ui.Sub(h.Snippet));
            body.Children.Add(new TextBlock { Text = h.Folder, FontSize = 11 }.Brush(TextBlock.ForegroundProperty, "FaintBrush"));
            resultsHost.Children.Add(Ui.Row(body, new Thickness(12, 9), new Thickness(0)));
        }
    }
}
