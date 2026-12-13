using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using WhiteboardPro.App.Services;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Export;

using Page = WhiteboardPro.Core.Board.Page;
using Patterns = WhiteboardPro.Core.Ink.Patterns;
using WhiteboardPro.App.Shell;

namespace WhiteboardPro.App.Board;

/// <summary>The board's commands: shapes, measuring tools, pictures, PDFs, clipboard, clear page and ending the lesson.</summary>
internal sealed partial class BoardView
{
    private readonly BoardClipboard _clip = new();
    private readonly TextBlock _busyText = Theme.Text("", 13, color: Microsoft.UI.Colors.White);
    private Border? _busy;

    // ---- busy toast ----

    private void SetBusy(string? text)
    {
        if (_busy is null)
        {
            _busy = new Border
            {
                Child = _busyText, Background = Theme.Brush(Theme.Slate900), CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 8, 16, 8),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 80, 0, 0), IsHitTestVisible = false,
            };
            Children.Add(_busy);
        }
        _busyText.Text = text ?? "";
        _busy.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- shapes ----

    private void ShowShapeMenu()
    {
        var row = Ui.Row(4, Theme.Text("Draw roughly, or insert:", 12, color: Theme.MutedForeground));
        var flyout = new Flyout { Content = row, Placement = FlyoutPlacementMode.Bottom };
        foreach (var (kind, glyph) in new[] { (ShapeKind.Rect, Glyphs.Rect), (ShapeKind.Ellipse, Glyphs.Ellipse), (ShapeKind.Triangle, Glyphs.Triangle), (ShapeKind.Line, Glyphs.Line), (ShapeKind.Arrow, Glyphs.Arrow) })
            row.Children.Add(Ui.Icon(glyph, $"Insert {kind}", () => { flyout.Hide(); InsertShape(kind); }));
        flyout.ShowAt(_toolButtons[Tool.Shapes]);
    }

    private void InsertShape(string kind)
    {
        var pg = _s.Model.CurrentPageObj;
        double cx = (pg?.Width ?? Page.DefaultW) / 2, cy = (pg?.Height ?? Page.DefaultH) / 2;
        bool line = kind is ShapeKind.Line or ShapeKind.Arrow;
        var o = new Obj
        {
            Kind = ObjKind.Shape, Shape = kind, Id = Ids.New("s"), Page = _s.Model.CurrentPage, Z = BoardEditor.NowZ(),
            X = line ? cx - 120 : cx - 100, Y = line ? cy : cy - 80, W = line ? 240 : 200, H = line ? 0 : 160,
            Color = PlainColor(), Width = Math.Max(2, _s.Editor.Width),
        };
        _s.Model.Commit([new Change(o.Id, o)]);
        SelectObjects([o.Id], keepAspect: false);
    }

    private string PlainColor() => Patterns.IsPattern(_s.Editor.Color) ? "#111827" : _s.Editor.Color;

    private void SelectObjects(IEnumerable<string> ids, bool keepAspect)
    {
        SetTool(Tool.Select);
        _s.Overlay.KeepAspect = keepAspect;
        _s.Editor.Select(ids, keepAspect);
    }

    private void SelectAll()
    {
        SetTool(Tool.Select);
        _s.Editor.Select(_s.Model.ForPage(_s.Model.CurrentPage).Select(o => o.Id).ToList());
    }

    // ---- protractor / ruler ----

    private void ToggleMeasure(bool ruler)
    {
        var st = ruler ? _s.Overlay.Ruler : _s.Overlay.Protractor;
        st.On = !st.On;
        Ui.SetActive(ruler ? _ruler : _protractor, st.On);
        _s.Overlay.Refresh();
    }

    // ---- pictures ----

    private async Task PickImageAsync()
    {
        var path = await Pickers.PickImageAsync(_s.Window.Hwnd);
        if (path is not null) await InsertImageAsync(await File.ReadAllBytesAsync(path));
    }

    public async Task InsertImageAsync(byte[] bytes)
    {
        var img = await _s.Canvas.CompressImageAsync(bytes);
        if (img is not { } i) { await _s.Window.ShowMessageAsync("Picture", "Sorry, that picture couldn't be read."); return; }
        var pg = _s.Model.CurrentPageObj;
        double W = pg?.Width ?? Page.DefaultW, H = pg?.Height ?? Page.DefaultH;
        // Screenshots are usually 2x: natural on-screen size, capped to 80% of the page.
        double k = Math.Min(Math.Min(W * 0.8 / i.W, H * 0.8 / i.H), 1);
        var o = new Obj
        {
            Kind = ObjKind.Image, Id = Ids.New("i"), Page = _s.Model.CurrentPage, Z = BoardEditor.NowZ(),
            X = (W - i.W * k) / 2, Y = (H - i.H * k) / 2, W = i.W * k, H = i.H * k, Src = i.Src,
        };
        _s.Model.Commit([new Change(o.Id, o)]);
        SelectObjects([o.Id], keepAspect: true);
        // Small pictures go straight to pupils so they appear at once, not after saving.
        if (i.Src.Length < 200_000) _s.Classroom.ToAll(new JsonObject { ["t"] = "obj", ["objs"] = new JsonArray((JsonNode)o.ToNode()) });
    }

    // ---- PDFs ----

    private async Task PickPdfAsync()
    {
        var path = await Pickers.PickPdfAsync(_s.Window.Hwnd);
        if (path is not null) await OpenPdfAsync(path);
    }

    public async Task OpenPdfAsync(string path)
    {
        SetBusy("Reading PDF…");
        var pdf = await PdfImport.OpenAsync(path);
        SetBusy(null);
        if (pdf is null || pdf.Pages == 0) { await _s.Window.ShowMessageAsync("PDF", "Sorry, that PDF couldn't be read."); return; }

        var pageNo = new NumberBox { Minimum = 1, Maximum = pdf.Pages, Value = 1, Width = 90, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        string? choice = null;
        var dialog = new ContentDialog { Title = "How would you like to add this PDF?", CloseButtonText = "Cancel" };
        Button Choice(string text, string key, bool primary = false) => Ui.TextButton(text, () => { choice = key; dialog.Hide(); }, primary);
        var addPages = Choice("Add as new pages", "pages", primary: true);
        var copilot = Choice("Feed to Copilot", "copilot");
        CopilotStyle.Apply(copilot);
        var one = Ui.Row(8, Theme.Text("Page", 13), pageNo, Choice("Add selected page to current page", "one"));
        foreach (var b in new FrameworkElement[] { addPages, copilot }) b.HorizontalAlignment = HorizontalAlignment.Stretch;
        dialog.Content = Ui.Column(10, Theme.Text($"{pdf.Pages} page{(pdf.Pages == 1 ? "" : "s")}", 13, color: Theme.MutedForeground), addPages, copilot, one);
        await _s.Window.ShowDialogAsync(dialog);
        if (choice is null) return;
        if (choice == "copilot") { OpenWorksheets(path); return; }

        try
        {
            if (choice == "pages")
            {
                SetBusy("Adding PDF…");
                var imgs = await pdf.RenderAsync(_s.Canvas.Device, 1, pdf.Pages, (n, t) => DispatcherQueue.TryEnqueue(() => SetBusy($"Adding PDF page {n} of {t}…")));
                var first = _s.Model.InsertPicturePages(imgs);
                if (first is not null) ScrollToCurrentSoon();
            }
            else
            {
                int n = (int)Math.Clamp(double.IsNaN(pageNo.Value) ? 1 : pageNo.Value, 1, pdf.Pages);
                SetBusy("Adding PDF…");
                var img = (await pdf.RenderAsync(_s.Canvas.Device, n, n))[0];
                var pg = _s.Model.CurrentPageObj;
                var o = new Obj
                {
                    Kind = ObjKind.Image, Id = Ids.New("i"), Page = _s.Model.CurrentPage, Z = BoardEditor.NowZ(),
                    X = 0, Y = 0, W = pg?.Width ?? Page.DefaultW, H = pg?.Height ?? Page.DefaultH, Src = img,
                };
                _s.Model.Commit([new Change(o.Id, o)]);
            }
        }
        catch (Exception e) { Log.Error("PDF import failed", e); await _s.Window.ShowMessageAsync("PDF", "Sorry, that PDF couldn't be read."); }
        finally { SetBusy(null); }
    }

    // ---- clipboard ----

    private bool CopySelected()
    {
        var ok = _clip.Copy(_s.Editor.Selected.Select(_s.Model.Get).OfType<Obj>());
        UpdateClipButtons();
        return ok;
    }

    private bool PasteClip()
    {
        if (!_clip.HasItems) return false;
        var copies = _clip.PasteOnto(_s.Model.CurrentPage, BoardEditor.NowZ());
        _s.Model.Commit(copies.Select(c => new Change(c.Id, c)).ToList());
        SelectObjects(copies.Select(c => c.Id), keepAspect: true);
        return true;
    }

    /// <summary>Ctrl+V: a picture on the Windows clipboard wins; otherwise the board's own clipboard.</summary>
    private async Task PasteAsync()
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.Bitmap))
            {
                var r = await data.GetBitmapAsync();
                using var s = await r.OpenReadAsync();
                using var ms = new MemoryStream();
                await s.AsStreamForRead().CopyToAsync(ms);
                await InsertImageAsync(ms.ToArray());
                return;
            }
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                foreach (var item in await data.GetStorageItemsAsync())
                    if (item is Windows.Storage.StorageFile f && IsImage(f.Path)) { await InsertImageAsync(await File.ReadAllBytesAsync(f.Path)); return; }
            }
        }
        catch (Exception e) { Log.Warn($"Clipboard read failed: {e.Message}"); }
        PasteClip();
    }

    private static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

    private void UpdateClipButtons()
    {
        _copy.IsEnabled = _s.Editor.Selected.Count > 0;
        _paste.IsEnabled = _clip.HasItems;
    }

    // ---- drag and drop ----

    private void EnableDrop()
    {
        AllowDrop = true;
        DragOver += (_, e) => { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy; };
        Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.FirstOrDefault() is not Windows.Storage.StorageFile f) return;
            if (Path.GetExtension(f.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) await OpenPdfAsync(f.Path);
            else if (IsImage(f.Path)) await InsertImageAsync(await File.ReadAllBytesAsync(f.Path));
        };
    }

    // ---- clear page ----

    private async Task ConfirmClearAsync()
    {
        if (await _s.Window.ConfirmAsync("Would you like to clear the whole page?", "Everything on this page will be removed for everyone. You can undo it.", "Clear page", danger: true))
        {
            _s.Overlay.EndEdit(commit: false);
            _s.Editor.Select([]);
            _s.Model.ClearPage(_s.Model.CurrentPage);
        }
    }

    // ---- selection actions ----

    private void UpdateSelected(Func<Obj, Obj> change)
    {
        var ch = _s.Editor.Selected.Select(_s.Model.Get).OfType<Obj>().Select(o => new Change(o.Id, change(o.Clone()))).ToList();
        if (ch.Count > 0) _s.Model.Commit(ch);
    }

    private void DeleteSelected()
    {
        var gone = _s.Editor.Selected.Select(_s.Model.Get).OfType<Obj>().Where(o => !(o.Kind == ObjKind.Image && o.Locked == true)).ToList();
        if (gone.Count > 0) _s.Model.Commit(gone.Select(o => new Change(o.Id, null)).ToList(), true, gone.Select(o => new Change(o.Id, o)).ToList());
        _s.Editor.Select([]);
    }

    // ---- end the lesson ----

    private async Task EndSessionAsync()
    {
        var d = new ContentDialog
        {
            Title = "End whiteboard session?",
            Content = new TextBlock { Text = "The current whiteboard will be erased after the session ends unless you save a copy.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Save as PDF & End", SecondaryButtonText = "End without saving", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        var r = await _s.Window.ShowDialogAsync(d);
        if (r == ContentDialogResult.Primary) await FinishAsync(save: true);
        else if (r == ContentDialogResult.Secondary
            && await _s.Window.ConfirmAsync("Are you sure?", "This permanently erases the whiteboard and disconnects every student.", "Erase & end", danger: true))
            await FinishAsync(save: false);
    }

    private async Task FinishAsync(bool save)
    {
        if (save)
        {
            // Pick where first: cancelling the save dialog leaves the lesson running.
            var path = await Pickers.PickSaveAsync(_s.Window.Hwnd, PdfWriter.FileName(DateTime.Now), "PDF document", ".pdf");
            if (path is null) return;
            SetBusy("Creating PDF…");
            try
            {
                var pages = new List<PdfWriter.Image>();
                foreach (var p in _s.Model.Pages)
                {
                    var (jpeg, w, h) = await _s.Canvas.RenderPageJpegAsync(p);
                    pages.Add(new PdfWriter.Image(jpeg, w, h, p.Width, p.Height));
                }
                var tmp = path + ".part";
                await using (var fs = File.Create(tmp)) PdfWriter.Write(fs, pages);
                File.Move(tmp, path, overwrite: true);
                Log.Info($"Saved the board as a PDF ({pages.Count} pages)");
            }
            catch (Exception e)
            {
                Log.Error("PDF export failed", e);
                SetBusy(null);
                await _s.Window.ShowMessageAsync("Save as PDF", "The PDF couldn't be created, so the session has not been ended.");
                return;
            }
        }
        SetBusy("Ending session…");
        _s.Classroom.ToAll(new JsonObject { ["t"] = "ended" });
        try { await AppServices.Api.EndAsync(); }
        catch (Exception e) { Log.Warn($"Ending on the website failed: {e.Message}"); }
        SetBusy(null);
        _s.Window.BoardEnded(null);
    }
}
