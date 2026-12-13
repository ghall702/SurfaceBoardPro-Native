using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using WhiteboardPro.App.Shell;

namespace WhiteboardPro.App.Board;

/// <summary>Creates the lesson screen for a session's state (GET /state).</summary>
internal static class BoardFactory
{
    public static UIElement Create(MainWindow window, JsonObject state) => new BoardView(new BoardSession(window, state));
}
