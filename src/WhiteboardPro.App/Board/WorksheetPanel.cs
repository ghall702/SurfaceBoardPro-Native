using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using WhiteboardPro.App.Services;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Worksheets;

namespace WhiteboardPro.App.Board;

/// <summary>
/// Copilot worksheets (worksheet-panel.tsx): upload a PDF, then insert single questions — every part, stitched
/// across halves and pages — onto the board; adjust a question's box; delete worksheets.
/// </summary>
internal sealed class WorksheetPanel : Grid
{
    private static readonly HttpClient Download = MakeClient();
    private readonly BoardView _view;
    private readonly BoardSession _s;
    private readonly TextBlock _title = Theme.Text("Copilot worksheets", 16, bold: true);
    private readonly Button _back;
    private readonly Border _busy = new() { Background = Theme.Brush(Theme.Sky50), Padding = new Thickness(16, 8, 16, 8), Visibility = Visibility.Collapsed };
    private readonly Border _msg = new() { Background = Theme.Brush(Theme.Amber50), Padding = new Thickness(16, 8, 16, 8), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _body = new() { Padding = new Thickness(16) };
    private readonly Dictionary<string, byte[]> _pageBytes = new();
    private Worksheet? _sheet;

    public event Action? Closed;

    private static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        ClientIdentity.Apply((k, v) => c.DefaultRequestHeaders.TryAddWithoutValidation(k, v));
        return c;
    }

    public WorksheetPanel(BoardView view, BoardSession s)
    {
        _view = view;
        _s = s;
        Width = 480;
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = Theme.Brush(Microsoft.UI.Colors.White);
        BorderBrush = Theme.Brush(Theme.Border);
        BorderThickness = new Thickness(1, 0, 0, 0);
        Shadow = new ThemeShadow();
        Translation = new System.Numerics.Vector3(0, 0, 32);

        _back = Ui.Icon(Glyphs.Back, "Back to worksheets", () => { _sheet = null; ShowList(); });
        var close = Ui.Icon(Glyphs.Close, "Close worksheets", () => Closed?.Invoke());
        var head = new Grid { Padding = new Thickness(16, 12, 16, 12), ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Background = new LinearGradientBrush
        {
            StartPoint = new(0, 0.5), EndPoint = new(1, 0.5),
            GradientStops = { new GradientStop { Color = Theme.Parse("#e0f2fe"), Offset = 0 }, new GradientStop { Color = Theme.Parse("#ede9fe"), Offset = 0.5 }, new GradientStop { Color = Theme.Parse("#fce7f3"), Offset = 1 } },
        };
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(close, 2);
        head.Children.Add(_back);
        head.Children.Add(_title);
        head.Children.Add(close);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_busy, 1);
        Grid.SetRow(_msg, 2);
        Grid.SetRow(_body, 3);
        root.Children.Add(head);
        root.Children.Add(_busy);
        root.Children.Add(_msg);
        root.Children.Add(_body);
        Children.Add(root);
        ShowList();
    }

    private void Busy(string? text)
    {
        _busy.Child = Ui.Row(8, new ProgressRing { IsActive = text is not null, Width = 16, Height = 16 }, Theme.Text(text ?? "", 13, color: Theme.Sky900));
        _busy.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Message(string? text)
    {
        _msg.Child = Theme.Text(text ?? "", 13, color: Theme.Amber900, wrap: true);
        _msg.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- list ----

    private async void ShowList()
    {
        _title.Text = "Copilot worksheets";
        _back.Visibility = Visibility.Collapsed;
        var col = Ui.Column(8);
        var upload = new Button
        {
            Content = Ui.Row(8, Theme.Glyph(Glyphs.Upload, 18, Theme.Primary), Theme.Text("Upload a PDF worksheet", 14, bold: true, color: Theme.Primary)),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(16, 22, 16, 22),
            CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(2), BorderBrush = Theme.Brush(Windows.UI.Color.FromArgb(102, 0x25, 0x63, 0xeb)),
            Background = Theme.Brush(Microsoft.UI.Colors.Transparent),
        };
        upload.Click += async (_, _) => { var p = await Pickers.PickPdfAsync(_s.Window.Hwnd); if (p is not null) await UploadAsync(p); };
        col.Children.Add(upload);
        var list = Ui.Column(8);
        list.Margin = new Thickness(0, 8, 0, 0);
        list.Children.Add(Theme.Text("Loading…", 13, color: Theme.MutedForeground));
        col.Children.Add(list);
        _body.Content = col;

        List<WorksheetRow> rows;
        try { rows = (await AppServices.Api.WorksheetsAsync()).Where(n => n is not null).Select(n => WorksheetRow.From(n!)).ToList(); }
        catch (ApiException e) { Log.Info($"Worksheets list failed: {e.Message}"); rows = []; }
        if (_sheet is not null) return;
        list.Children.Clear();
        if (rows.Count == 0) list.Children.Add(Theme.Text("No worksheets yet.", 13, color: Theme.MutedForeground));
        foreach (var r in rows)
        {
            var open = new Button
            {
                Content = Ui.Column(2, Theme.Text(r.Title, 14, bold: true), Theme.Text(r.Detail(), 12, color: Theme.MutedForeground)),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Theme.Brush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            };
            open.Click += (_, _) => _ = OpenAsync(r.Id);
            var del = Ui.Icon(Glyphs.Delete, $"Delete {r.Title}", async () =>
            {
                if (!await _s.Window.ConfirmAsync("Delete worksheet", $"Delete \"{r.Title}\"?", "Delete", danger: true)) return;
                try { await AppServices.Api.DeleteWorksheetAsync(r.Id); } catch (ApiException e) { Message($"Couldn't delete it: {e.Message}"); }
                ShowList();
            }, 32, 14);
            var g = new Grid { ColumnSpacing = 8 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(del, 1);
            g.Children.Add(open);
            g.Children.Add(del);
            list.Children.Add(new Border { Child = g, BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(4) });
        }
    }

    // ---- upload ----

    public async Task UploadAsync(string path)
    {
        Message(null);
        try
        {
            Busy("Reading the PDF…");
            var bytes = await File.ReadAllBytesAsync(path);
            var text = await Task.Run(() => PdfText.Read(bytes));
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var doc = await PdfDocument.LoadFromFileAsync(file);
            int n = (int)Math.Min(doc.PageCount, PdfText.MaxPages);
            var pages = new JsonArray();
            for (int i = 0; i < n; i++)
            {
                Busy($"Reading page {i + 1} of {doc.PageCount}…");
                using var page = doc.GetPage((uint)i);
                double w = page.Size.Width, h = page.Size.Height, k = WorksheetMath.RenderScale(w, h);
                using var raw = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(raw, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Round(w * k), DestinationHeight = (uint)Math.Round(h * k), BackgroundColor = Microsoft.UI.Colors.White });
                raw.Seek(0);
                using var bmp = await CanvasBitmap.LoadAsync(_s.Canvas.Device, raw, 96);
                using var ms = new MemoryStream();
                await bmp.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Jpeg, 0.85f);
                var items = i < text.Count ? text[i].Items : [];
                pages.Add(new JsonObject
                {
                    ["jpeg"] = "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()),
                    ["w"] = (int)Math.Floor(w + 0.5), ["h"] = (int)Math.Floor(h + 0.5),
                    ["items"] = new JsonArray(items.Select(t => (JsonNode)t.ToJson()).ToArray()),
                });
            }
            Busy("Copilot is finding the questions…");
            var r = await AppServices.Api.CreateWorksheetAsync(WorksheetMath.TitleFrom(Path.GetFileName(path)), pages);
            if (r["note"]?.ToString() is { Length: > 0 } note) Message(note);
            if (r["id"]?.ToString() is { Length: > 0 } id) await OpenAsync(id);
        }
        catch (Exception e) { Log.Error("Worksheet upload failed", e); Message("Sorry, that worksheet couldn't be read."); }
        finally { Busy(null); }
    }

    // ---- one worksheet ----

    private async Task OpenAsync(string id)
    {
        Busy("Opening…");
        try { _sheet = Worksheet.From(await AppServices.Api.WorksheetAsync(id)); ShowSheet(); }
        catch (ApiException e) { Message($"Couldn't open it: {e.Message}"); }
        finally { Busy(null); }
    }

    private async Task<byte[]> PageBytesAsync(int page)
    {
        var url = _sheet!.Pages[page].Url;
        if (_pageBytes.TryGetValue(url, out var b)) return b;
        b = url.StartsWith("data:", StringComparison.Ordinal) ? ImageCache.Decode(url) ?? [] : await Download.GetByteArrayAsync(url);
        _pageBytes[url] = b;
        return b;
    }

    private void ShowSheet()
    {
        var sheet = _sheet!;
        _title.Text = sheet.Title;
        _back.Visibility = Visibility.Visible;
        var col = Ui.Column(12);
        for (int qi = 0; qi < sheet.Questions.Count; qi++)
        {
            int index = qi;
            var q = sheet.Questions[qi];
            var insert = new Button
            {
                Content = Theme.Text(q.InsertLabel, 14, bold: true, color: Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(0), Padding = new Thickness(16, 8, 16, 8),
                Background = new LinearGradientBrush
                {
                    StartPoint = new(0, 0.5), EndPoint = new(1, 0.5),
                    GradientStops = { new GradientStop { Color = Theme.Parse("#0ea5e9"), Offset = 0 }, new GradientStop { Color = Theme.Parse("#8b5cf6"), Offset = 0.5 }, new GradientStop { Color = Theme.Parse("#ec4899"), Offset = 1 } },
                },
            };
            insert.Click += (_, _) => _ = InsertAsync(q.Pieces);
            var adjust = Ui.Icon(Glyphs.Edit, $"Adjust question {q.Number}", () => ShowEditor(index));
            ToolTipService.SetToolTip(adjust, "Adjust the box");
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(adjust, 1);
            row.Children.Add(insert);
            row.Children.Add(adjust);
            var thumb = Ui.Column(4);
            foreach (var pc in q.Pieces) thumb.Children.Add(Thumb(pc));
            col.Children.Add(new Border { Child = Ui.Column(0, thumb, row), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(12) });
        }
        var whole = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        for (int pi = 0; pi < sheet.Pages.Count; pi++)
        {
            int page = pi;
            var b = Ui.TextButton($"Insert whole page {pi + 1}", () => _ = InsertAsync([Piece.WholePage0 with { Page = page }]));
            b.BorderThickness = new Thickness(1); b.BorderBrush = Theme.Brush(Theme.Border); b.Margin = new Thickness(0, 0, 8, 8);
            whole.Children.Add(b);
        }
        col.Children.Add(whole);
        _body.Content = col;
    }

    /// <summary>The crop at its true shape: the page picture scaled so exactly the piece fills the box.</summary>
    private FrameworkElement Thumb(Piece pc)
    {
        var pg = _sheet!.Pages[pc.Page];
        double boxW = 440, boxH = boxW * (pc.H * pg.H) / Math.Max(1e-6, pc.W * pg.W);
        var img = new Image { Stretch = Stretch.Fill, Width = boxW / pc.W, Height = boxH / pc.H };
        Canvas.SetLeft(img, -pc.X / pc.W * boxW);
        Canvas.SetTop(img, -pc.Y / pc.H * boxH);
        var c = new Canvas { Width = boxW, Height = boxH, Clip = new RectangleGeometry { Rect = new(0, 0, boxW, boxH) }, Background = Theme.Brush(Microsoft.UI.Colors.White) };
        c.Children.Add(img);
        _ = LoadInto(img, pc.Page);
        return new Viewbox { Child = c, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private async Task LoadInto(Image img, int page)
    {
        try
        {
            var bytes = await PageBytesAsync(page);
            var bmp = new BitmapImage();
            using var s = new MemoryStream(bytes).AsRandomAccessStream();
            await bmp.SetSourceAsync(s);
            img.Source = bmp;
        }
        catch (Exception e) { Log.Warn($"Worksheet page picture failed: {e.Message}"); }
    }

    private async Task InsertAsync(IReadOnlyList<Piece> pieces)
    {
        Busy("Adding to the board…");
        try
        {
            var dev = _s.Canvas.Device;
            var bitmaps = new Dictionary<int, CanvasBitmap>();
            foreach (var p in pieces.Select(p => p.Page).Distinct())
            {
                using var s = new MemoryStream(await PageBytesAsync(p)).AsRandomAccessStream();
                bitmaps[p] = await CanvasBitmap.LoadAsync(dev, s, 96);
            }
            var (w, h, parts) = WorksheetMath.Stack(pieces, p => (bitmaps[p].SizeInPixels.Width, bitmaps[p].SizeInPixels.Height));
            using var target = new CanvasRenderTarget(dev, Math.Max(1, w), Math.Max(1, h), 96);
            using (var ds = target.CreateDrawingSession())
            {
                ds.Clear(Microsoft.UI.Colors.White);
                foreach (var (page, sx, sy, sw, sh, dy) in parts)
                    ds.DrawImage(bitmaps[page], new Windows.Foundation.Rect(0, dy, sw, sh), new Windows.Foundation.Rect(sx, sy, sw, sh));
            }
            foreach (var b in bitmaps.Values) b.Dispose();
            using var ms = new MemoryStream();
            await target.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Png);
            await _view.InsertImageAsync(ms.ToArray());
        }
        catch (Exception e) { Log.Error("Inserting a question failed", e); Message("Couldn't cut that out — try reopening the worksheet."); }
        finally { Busy(null); }
    }

    // ---- box editor ----

    private void ShowEditor(int qIndex)
    {
        var sheet = _sheet!;
        var q = sheet.Questions[qIndex];
        var pieces = q.Pieces.ToList();
        int idx = 0;
        var col = Ui.Column(12);
        var heading = Theme.Text("", 14, bold: true);
        var tabs = Ui.Row(4);
        var stage = new Grid();
        col.Children.Add(heading);
        col.Children.Add(tabs);
        col.Children.Add(stage);

        void Build()
        {
            heading.Text = $"Question {q.Number}" + (pieces.Count > 1 ? $" · piece {idx + 1} of {pieces.Count}" : "");
            tabs.Children.Clear();
            if (pieces.Count > 1)
                for (int i = 0; i < pieces.Count; i++)
                {
                    int j = i;
                    var t = Ui.TextButton($"Piece {i + 1}", () => { idx = j; Build(); }, primary: i == idx);
                    if (i != idx) { t.BorderThickness = new Thickness(1); t.BorderBrush = Theme.Brush(Theme.Border); }
                    tabs.Children.Add(t);
                }
            var pc = pieces[idx];
            var pg = sheet.Pages[pc.Page];
            double W = 440, H = W * pg.H / pg.W;
            var canvas = new Canvas { Width = W, Height = H, Background = Theme.Brush(Microsoft.UI.Colors.White) };
            var img = new Image { Width = W, Height = H, Stretch = Stretch.Fill };
            _ = LoadInto(img, pc.Page);
            canvas.Children.Add(img);
            var magenta = Theme.Parse("#d946ef");
            var box = new Border { BorderBrush = Theme.Brush(magenta), BorderThickness = new Thickness(2), Background = Theme.Brush(Windows.UI.Color.FromArgb(26, 0xd9, 0x46, 0xef)) };
            var tl = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Theme.Brush(magenta), BorderBrush = Theme.Brush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(2) };
            var br = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Theme.Brush(magenta), BorderBrush = Theme.Brush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(2) };
            canvas.Children.Add(box);
            canvas.Children.Add(tl);
            canvas.Children.Add(br);
            void Place()
            {
                var p = pieces[idx];
                Canvas.SetLeft(box, p.X * W); Canvas.SetTop(box, p.Y * H); box.Width = p.W * W; box.Height = p.H * H;
                Canvas.SetLeft(tl, p.X * W - 8); Canvas.SetTop(tl, p.Y * H - 8);
                Canvas.SetLeft(br, (p.X + p.W) * W - 8); Canvas.SetTop(br, (p.Y + p.H) * H - 8);
            }
            void Drag(FrameworkElement e, Func<Piece, double, double, Piece> f)
            {
                Windows.Foundation.Point start = default;
                Piece? orig = null;
                e.PointerPressed += (_, a) => { a.Handled = true; e.CapturePointer(a.Pointer); start = a.GetCurrentPoint(canvas).Position; orig = pieces[idx]; };
                e.PointerMoved += (_, a) =>
                {
                    if (orig is null) return;
                    var p = a.GetCurrentPoint(canvas).Position;
                    pieces[idx] = f(orig, (p.X - start.X) / W, (p.Y - start.Y) / H);
                    Place();
                };
                e.PointerReleased += (_, _) => { orig = null; e.ReleasePointerCaptures(); };
                e.PointerCaptureLost += (_, _) => orig = null;
            }
            Drag(box, (o, dx, dy) => o.Move(dx, dy));
            Drag(tl, (o, dx, dy) => o.DragTopLeft(dx, dy));
            Drag(br, (o, dx, dy) => o.DragBottomRight(dx, dy));
            Place();
            stage.Children.Clear();
            stage.Children.Add(new Viewbox { Child = canvas, Stretch = Stretch.Uniform });
        }

        var cancel = Ui.TextButton("Cancel", ShowSheet);
        cancel.BorderThickness = new Thickness(1); cancel.BorderBrush = Theme.Brush(Theme.Border);
        var save = Ui.TextButton("Save box", async () =>
        {
            var next = sheet.Questions.Select((x, i) => i == qIndex ? x with { Pieces = pieces.ToList() } : x).ToList();
            _sheet = sheet with { Questions = next };
            ShowSheet();
            try { await AppServices.Api.SaveQuestionsAsync(sheet.Id, new JsonArray(next.Select(x => (JsonNode)x.ToJson()).ToArray())); }
            catch (ApiException e) { Message($"Couldn't save the box: {e.Message}"); }
        }, primary: true);
        var actions = Ui.Row(8, cancel, save);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        col.Children.Add(actions);
        Build();
        _body.Content = col;
    }
}
