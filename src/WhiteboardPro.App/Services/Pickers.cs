using Windows.Storage.Pickers;

namespace WhiteboardPro.App.Services;

/// <summary>System file pickers, initialised with the window handle (required for desktop apps).</summary>
internal static class Pickers
{
    public static async Task<string?> PickFileAsync(nint hwnd, params string[] extensions)
    {
        var p = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in extensions) p.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSingleFileAsync();
        return f?.Path;
    }

    public static Task<string?> PickImageAsync(nint hwnd) => PickFileAsync(hwnd, ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp");
    public static Task<string?> PickPdfAsync(nint hwnd) => PickFileAsync(hwnd, ".pdf");

    /// <summary>Returns null when the user cancels (which must never end the lesson).</summary>
    public static async Task<string?> PickSaveAsync(nint hwnd, string suggestedName, string label, string extension)
    {
        var p = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        p.FileTypeChoices.Add(label, new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSaveFileAsync();
        return f?.Path;
    }
}
