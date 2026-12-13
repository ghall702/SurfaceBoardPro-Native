using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using WhiteboardPro.App.Shell;

namespace WhiteboardPro.App.Board;

/// <summary>Creates the board for a session's state (milestone 1: placeholder until the canvas lands).</summary>
internal static class BoardFactory
{
    public static UIElement Create(MainWindow window, JsonObject state) =>
        Theme.Text($"Board {state["sessionId"]} is open. The canvas arrives in milestone 3.", 16);
}
