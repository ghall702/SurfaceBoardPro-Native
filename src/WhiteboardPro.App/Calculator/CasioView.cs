using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using WhiteboardPro.Core.Calculator;

namespace WhiteboardPro.App.Calculator;

/// <summary>
/// casio.tsx: the on-screen Casio fx-85GT PLUS, laid out key-for-key. A pure view: state in, key ids out.
/// Built as a 350-wide element; the panel scales it to fit.
/// </summary>
internal static class CasioView
{
    // Colours: an approximation of the real calculator (the website's calc CSS wasn't available).
    private static readonly Color Body = Theme.Rgb(0x23, 0x27, 0x2e), KeyFn = Theme.Rgb(0x3b, 0x41, 0x4a), KeyNum = Theme.Rgb(0x50, 0x57, 0x61),
        KeyDel = Theme.Rgb(0xd9, 0x8c, 0x2b), KeyMod = Theme.Rgb(0x2f, 0x34, 0x3b), KeyLit = Theme.Rgb(0xf5, 0xb9, 0x42),
        ShiftLabel = Theme.Rgb(0xf5, 0xb9, 0x42), AlphaLabel = Theme.Rgb(0xf8, 0x71, 0x71), Lcd = Theme.Rgb(0xc8, 0xd2, 0xb6),
        Ink = Theme.Rgb(0x1b, 0x24, 0x16), Bezel = Theme.Rgb(0x14, 0x17, 0x1b), Silver = Theme.Rgb(0xc9, 0xcd, 0xd3);

    private static readonly Dictionary<string, string> Label = new()
    {
        ["×₁₀"] = "×10", ["reg:A"] = "A", ["reg:B"] = "B", ["reg:C"] = "C", ["reg:r"] = "r",
    };

    public static readonly Dictionary<Windows.System.VirtualKey, string> Keyboard = new()
    {
        [Windows.System.VirtualKey.Left] = "left", [Windows.System.VirtualKey.Right] = "right", [Windows.System.VirtualKey.Up] = "up",
        [Windows.System.VirtualKey.Down] = "down", [Windows.System.VirtualKey.Back] = "del", [Windows.System.VirtualKey.Delete] = "del",
        [Windows.System.VirtualKey.Escape] = "ac", [Windows.System.VirtualKey.Enter] = "eq", [Windows.System.VirtualKey.Add] = "add",
        [Windows.System.VirtualKey.Subtract] = "sub", [Windows.System.VirtualKey.Multiply] = "mul", [Windows.System.VirtualKey.Divide] = "div",
        [Windows.System.VirtualKey.Decimal] = "dot",
    };

    /// <summary>Typed characters (for keys that depend on the layout: = + - * / . ( ) ^ and digits).</summary>
    public static string? FromChar(char c) => c switch
    {
        >= '0' and <= '9' => "n" + c,
        '=' => "eq", '+' => "add", '-' => "sub", '*' => "mul", '/' => "div", '.' => "dot", '(' => "lp", ')' => "rp", '^' => "pow",
        _ => null,
    };

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";
    private static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static double D(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    private static TextBlock T(string text, double size, Color color, bool bold = false, bool italic = false, string? font = null) => new()
    {
        Text = text, FontSize = size, Foreground = Theme.Brush(color), FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
        FontStyle = italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal, FontFamily = font is null ? Theme.Font : new FontFamily(font),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static FrameworkElement Build(JsonObject s, CalcEngine engine, Action<string> press)
    {
        var col = new StackPanel { Width = 350, Padding = new Thickness(14, 16, 14, 20), Spacing = 0 };
        var root = new Border { Child = col, Background = Theme.Brush(Body), CornerRadius = new CornerRadius(28) };

        // ---- branding ----
        var head = new Grid { Padding = new Thickness(4, 0, 4, 0) };
        head.Children.Add(new StackPanel
        {
            Spacing = 4, Padding = new Thickness(0, 4, 0, 0),
            Children = { T("CASIO", 19, Silver, bold: true), T("fx-85GT PLUS", 13, Silver, italic: true, font: "Georgia"), T("NATURAL-V.P.A.M.", 8.5, Silver, bold: true, italic: true) },
        });
        var solar = new Grid { Width = 132, Height = 28, CornerRadius = new CornerRadius(3), ColumnSpacing = 1, Background = Theme.Brush(Theme.Rgb(0x10, 0x10, 0x10)) };
        for (int i = 0; i < 4; i++)
        {
            solar.ColumnDefinitions.Add(new ColumnDefinition());
            var cell = new Rectangle { Fill = Theme.Brush(Theme.Rgb(0x4a, 0x2e, 0x25)) };
            Grid.SetColumn(cell, i);
            solar.Children.Add(cell);
        }
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Spacing = 4, Children = { solar, T("TWO WAY POWER", 7, Silver, bold: true) } };
        ((TextBlock)right.Children[1]).HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(right);
        col.Children.Add(head);

        col.Children.Add(Screen(s, engine, press));

        // ---- keys ----
        var keys = engine.TopKeys.Concat(engine.FnKeys).Where(k => k is not null).GroupBy(k => S(k!["id"])).ToDictionary(g => g.Key, g => (JsonObject)g.First()!);
        var top = Grid6(2, 32);
        top.Margin = new Thickness(0, 12, 0, 0);
        void Put(string id, int c, int r) { var cell = Cell(keys[id], s, press, big: false); Grid.SetColumn(cell, c); Grid.SetRow(cell, r); top.Children.Add(cell); }
        Put("shift", 0, 0); Put("alpha", 1, 0); Put("mode", 4, 0); Put("on", 5, 0);
        Put("abs", 0, 1); Put("cube", 1, 1); Put("inv", 4, 1); Put("loga", 5, 1);
        var replay = Replay(press);
        Grid.SetColumn(replay, 2); Grid.SetColumnSpan(replay, 2); Grid.SetRowSpan(replay, 2);
        top.Children.Add(replay);
        col.Children.Add(top);

        var fn = engine.FnKeys.Skip(4).Where(k => k is not null).Select(k => (JsonObject)k!).ToList();
        var fnGrid = Grid6((fn.Count + 5) / 6, 32);
        fnGrid.Margin = new Thickness(0, 4, 0, 0);
        for (int i = 0; i < fn.Count; i++) { var c = Cell(fn[i], s, press, false); Grid.SetColumn(c, i % 6); Grid.SetRow(c, i / 6); fnGrid.Children.Add(c); }
        col.Children.Add(fnGrid);

        var num = engine.NumKeys.Where(k => k is not null).Select(k => (JsonObject)k!).ToList();
        var numGrid = new Grid { ColumnSpacing = 8, RowSpacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        for (int i = 0; i < 5; i++) numGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < (num.Count + 4) / 5; i++) numGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < num.Count; i++) { var c = Cell(num[i], s, press, true); Grid.SetColumn(c, i % 5); Grid.SetRow(c, i / 5); numGrid.Children.Add(c); }
        col.Children.Add(numGrid);
        return root;
    }

    private static Grid Grid6(int rows, double _)
    {
        var g = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
        for (int i = 0; i < 6; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < rows; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        return g;
    }

    private static FrameworkElement Replay(Action<string> press)
    {
        var size = 78.0;
        var g = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Ellipse { Fill = Theme.Brush(Theme.Rgb(0x8f, 0x95, 0x9e)) });
        var label = T("REPLAY", 8, Theme.Rgb(0x23, 0x27, 0x2e), bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Opacity = 0.6;
        g.Children.Add(label);
        Button Arrow(string id, string name, string glyph, HorizontalAlignment h, VerticalAlignment v, double w, double hgt)
        {
            var b = new Button
            {
                Content = T(glyph, 9, Theme.Rgb(0x23, 0x27, 0x2e)), Width = w, Height = hgt, Padding = new Thickness(0),
                Background = Theme.Brush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), HorizontalAlignment = h, VerticalAlignment = v,
                CornerRadius = new CornerRadius(size / 2),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
            ToolTipService.SetToolTip(b, name);
            b.Click += (_, _) => press(id);
            return b;
        }
        g.Children.Add(Arrow("up", "Up", "▲", HorizontalAlignment.Center, VerticalAlignment.Top, size / 2, size / 3));
        g.Children.Add(Arrow("down", "Down", "▼", HorizontalAlignment.Center, VerticalAlignment.Bottom, size / 2, size / 3));
        g.Children.Add(Arrow("left", "Left", "◀", HorizontalAlignment.Left, VerticalAlignment.Center, size / 3, size / 2));
        g.Children.Add(Arrow("right", "Right", "▶", HorizontalAlignment.Right, VerticalAlignment.Center, size / 3, size / 2));
        return g;
    }

    private static FrameworkElement Face(JsonObject k, Color fg, double size)
    {
        var id = S(k["id"]);
        StackPanel Pow(string a, string b, bool sub = false) => new()
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { T(a, size, fg, italic: a == "x"), new TextBlock { Text = b, FontSize = size * 0.7, Foreground = Theme.Brush(fg), Margin = new Thickness(1, sub ? 6 : -6, 0, 0) } },
        };
        return id switch
        {
            "frac" => new StackPanel { Children = { T("▭", 8, fg), new Rectangle { Height = 1, Width = 9, Fill = Theme.Brush(fg) }, T("▭", 8, fg) } },
            "sqrt" => T("√▭", size, fg),
            "sq" => Pow("x", "2"),
            "cube" => Pow("x", "3"),
            "inv" => Pow("x", "−1"),
            "pow" => Pow("x", "▫"),
            "loga" => new StackPanel { Orientation = Orientation.Horizontal, Children = { T("log", size, fg), new TextBlock { Text = "▫", FontSize = size * 0.7, Foreground = Theme.Brush(fg), Margin = new Thickness(0, 6, 0, 0) }, T("▫", size, fg) } },
            "exp" => Pow("×10", "x"),
            _ => T(S(k["label"]), size, fg, bold: true),
        };
    }

    private static FrameworkElement Cell(JsonObject k, JsonObject s, Action<string> press, bool big)
    {
        var id = S(k["id"]);
        var tone = S(k["tone"]);
        bool lit = (id == "shift" && B(s["shift"])) || (id == "alpha" && B(s["alpha"]));
        var bg = lit ? KeyLit : tone switch { "num" => KeyNum, "del" => KeyDel, "mod" => KeyMod, _ => KeyFn };
        var fg = tone == "del" || lit ? Theme.Rgb(0x1a, 0x1a, 0x1a) : Microsoft.UI.Colors.White;
        var labels = new Grid { Height = 12 };
        var sh = T(S(k["shift"]), 7.5, ShiftLabel, bold: true);
        sh.VerticalAlignment = VerticalAlignment.Bottom;
        var al = T(S(k["alpha"]), 7.5, AlphaLabel, bold: true);
        al.VerticalAlignment = VerticalAlignment.Bottom;
        al.HorizontalAlignment = HorizontalAlignment.Right;
        sh.TextTrimming = al.TextTrimming = TextTrimming.Clip;
        labels.Children.Add(sh);
        labels.Children.Add(al);
        var b = new Button
        {
            Content = Face(k, fg, big ? 17 : tone == "mod" ? 9 : 11), Height = big ? 44 : 32, HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Theme.Brush(bg), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), Padding = new Thickness(0),
        };
        var label = S(k["label"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
        var tip = string.Join(" · ", new[] { label, k["shift"] is null ? null : $"SHIFT: {S(k["shift"])}", k["alpha"] is null ? null : $"ALPHA: {S(k["alpha"])}" }.Where(x => !string.IsNullOrEmpty(x)));
        ToolTipService.SetToolTip(b, tip);
        b.Click += (_, _) => press(id);
        return new StackPanel { Children = { labels, b } };
    }

    // ---- screen ----

    private static FrameworkElement Screen(JsonObject s, CalcEngine engine, Action<string> press)
    {
        var setup = s["setup"]!;
        var vars = s["vars"] as JsonObject;
        bool off = B(s["off"]), done = B(s["done"]);
        var hist = s["hist"] as JsonArray;
        int histPos = (int)D(s["histPos"]);
        var ind = new (string, bool)[]
        {
            ("S", B(s["shift"])), ("A", B(s["alpha"])), ("M", D(vars?["M"]) != 0), ("STO", B(s["sto"])), ("RCL", B(s["rcl"])), ("STAT", S(s["mode"]) == "STAT"),
            (S(s["angle"]), true), ("FIX", S(setup["disp"]) == "Fix"), ("SCI", S(setup["disp"]) == "Sci"), ("Math", S(setup["input"]) == "Math" && S(s["mode"]) != "STAT"),
            ("▲", done && histPos > 0), ("▼", done && histPos >= 0 && histPos < (hist?.Count ?? 0) - 1), ("Disp", D(s["stmt"]) >= 0),
        };
        var indRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Height = 14 };
        if (!off) foreach (var (l, on) in ind) { var t = T(l, 8.5, Ink, bold: true); t.Opacity = on ? 1 : 0; indRow.Children.Add(t); }

        FrameworkElement body;
        var menu = engine.MenuView(s);
        var mode = S(s["mode"]);
        if (off) body = new Grid();
        else if (menu is not null) body = Menu(s, menu);
        else if (s["error"] is JsonValue err && err.TryGetValue<string>(out var e))
            body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { Centered(e, 15), Centered("[AC] :Cancel", 13), Centered("[◀][▶]:Goto", 13) } };
        else if (mode == "STAT" && S(s["stat"]?["view"]) == "edit") body = StatEditor(s, engine, press);
        else if (mode == "TABLE" && S(s["table"]?["stage"]) == "show") body = TableView(s, engine);
        else if (mode == "TABLE" && S(s["table"]?["stage"]) != "f")
        {
            var field = S(s["table"]!["stage"]);
            var q = field == "start" ? "Start?" : field == "end" ? "End?" : "Step?";
            FrameworkElement v = (s["tokens"] as JsonArray)?.Count > 0 ? Expression(s, engine, press) : T(engine.OutText(engine.NumOut(D(s["table"]![field]), setup)), 15, Ink, font: "Consolas");
            v.HorizontalAlignment = HorizontalAlignment.Right;
            body = new StackPanel { Children = { T(q, 15, Ink, font: "Consolas"), v } };
        }
        else
        {
            var expr = Expression(s, engine, press, mode == "TABLE" ? "f(X)=" : "");
            var result = new Grid { MinHeight = 36 };
            if (done)
            {
                JsonNode? o = s["alt"] is JsonObject alt ? alt
                    : s["eng"] is JsonValue eng && s["value"] is JsonValue val ? engine.NumOut(val.GetValue<double>(), setup, (int)eng.GetValue<double>())
                    : (s["outs"] as JsonArray)?.ElementAtOrDefault((int)D(s["outIdx"]));
                bool line = mode == "STAT" || S(setup["output"]) == "Line" || S(setup["input"]) == "Line";
                var r = o is null ? new TextBlock() : Result(o, line, engine);
                r.HorizontalAlignment = HorizontalAlignment.Right;
                r.VerticalAlignment = VerticalAlignment.Bottom;
                result.Children.Add(r);
            }
            body = new StackPanel { Children = { expr, result } };
        }

        var lcd = new StackPanel { Children = { indRow, body } };
        var screen = new Border
        {
            Child = lcd, Height = 118, Background = Theme.Brush(Lcd), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 4),
            Opacity = 0.75 + D(setup["contrast"]) * 0.025,
        };
        return new Border { Child = screen, Background = Theme.Brush(Bezel), CornerRadius = new CornerRadius(14), Padding = new Thickness(8), Margin = new Thickness(0, 12, 0, 0) };
    }

    private static TextBlock Centered(string s, double size) { var t = T(s, size, Ink, font: "Consolas"); t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    private static FrameworkElement Menu(JsonObject s, JsonObject menu)
    {
        var col = new StackPanel();
        if (menu["title"] is JsonValue title) col.Children.Add(T(S(title), 13, Ink, font: "Consolas"));
        if (S(s["menu"]) == "cont")
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Height = 10, Margin = new Thickness(0, 4, 0, 4) };
            int c = (int)D(s["setup"]!["contrast"]);
            for (int i = 0; i < 11; i++) bar.Children.Add(new Rectangle { Width = 14, Fill = i <= c ? Theme.Brush(Ink) : null, Stroke = Theme.Brush(Ink), StrokeThickness = 1 });
            col.Children.Add(bar);
        }
        var items = new Grid { ColumnSpacing = 8 };
        items.ColumnDefinitions.Add(new ColumnDefinition());
        items.ColumnDefinitions.Add(new ColumnDefinition());
        var list = (menu["items"] as JsonArray)?.Select(S).ToList() ?? [];
        for (int i = 0; i < (list.Count + 1) / 2; i++) items.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < list.Count; i++)
        {
            var t = T(list[i], 13, Ink, font: "Consolas");
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(t, i % 2); Grid.SetRow(t, i / 2);
            items.Children.Add(t);
        }
        col.Children.Add(items);
        foreach (var f in (menu["foot"] as JsonArray)?.Select(S) ?? [])
        {
            var t = T(f, 13, Ink, font: "Consolas");
            if (S(s["menu"]).StartsWith("msg:")) t.HorizontalAlignment = HorizontalAlignment.Center;
            col.Children.Add(t);
        }
        var g = new Grid();
        g.Children.Add(col);
        if (menu["more"] is JsonValue more)
        {
            var m = T(S(more) == "down" ? "▼" : "▲", 10, Ink);
            m.HorizontalAlignment = HorizontalAlignment.Right; m.VerticalAlignment = VerticalAlignment.Top; m.Margin = new Thickness(0, 4, 0, 0);
            g.Children.Add(m);
        }
        return g;
    }

    // ---- expression (Natural Display) ----

    private const double ExprSize = 17;

    private static StackPanel HRow() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    private static FrameworkElement Expression(JsonObject s, CalcEngine engine, Action<string> press, string prefix = "")
    {
        var tokens = (s["tokens"] as JsonArray)?.Select(S).ToList() ?? [];
        var tokArr = s["tokens"] as JsonArray ?? [];
        int cursor = engine.CursorIndex(s);
        bool showCaret = !B(s["done"]) && !B(s["off"]);
        bool over = B(s["overwrite"]);
        bool IsDigit(int i) => i >= 0 && i < tokens.Count && tokens[i].Length == 1 && (char.IsDigit(tokens[i][0]) || tokens[i] == ".");
        bool InExp(int i)
        {
            if (!IsDigit(i) && tokens[i] != "-") return false;
            int j = i - 1;
            while (j >= 0 && (IsDigit(j) || tokens[j] == "-")) j--;
            return j >= 0 && tokens[j] == "×₁₀";
        }
        FrameworkElement Caret() => over
            ? new Rectangle { Width = 9, Height = 2, Fill = Theme.Brush(Ink), VerticalAlignment = VerticalAlignment.Bottom }
            : new Rectangle { Width = 1.5, Height = ExprSize + 2, Fill = Theme.Brush(Ink) };
        FrameworkElement Tap(FrameworkElement e, int at) { e.Tapped += (_, a) => { a.Handled = true; press($"@cursor:{at}"); }; return e; }

        StackPanel Range(int start, int end, bool rec, double size)
        {
            var row = HRow();
            for (int i = start; i < end; i++)
            {
                if (showCaret && cursor == i) row.Children.Add(Caret());
                var t = tokens[i];
                var b = engine.Arity.ContainsKey(t) ? engine.TemplateBounds(tokArr, i) : null;
                int bEnd = b is null ? -1 : (int)D(b["end"]);
                if (b is not null && bEnd < end)
                {
                    var f = engine.FieldsOf(b);
                    FrameworkElement Field(int n, double sz) => Tap(Range(f[n].From, f[n].To, t == "⟦rec", sz), f[n].To);
                    FrameworkElement Frac(int a, int z) => new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0),
                        Children = { Center(Field(a, size * 0.85)), new Rectangle { Height = 1.2, Fill = Theme.Brush(Ink), HorizontalAlignment = HorizontalAlignment.Stretch }, Center(Field(z, size * 0.85)) },
                    };
                    FrameworkElement Root(int n, FrameworkElement? index = null)
                    {
                        var rad = new Border { Child = Field(n, size), BorderBrush = Theme.Brush(Ink), BorderThickness = new Thickness(0, 1.2, 0, 0), Padding = new Thickness(1, 1, 1, 0) };
                        var r = HRow();
                        if (index is not null) { index.VerticalAlignment = VerticalAlignment.Top; r.Children.Add(index); }
                        r.Children.Add(T("√", size, Ink, font: "Consolas"));
                        r.Children.Add(rad);
                        return r;
                    }
                    FrameworkElement Sup(FrameworkElement e) { e.Margin = new Thickness(1, 0, 0, size * 0.5); e.VerticalAlignment = VerticalAlignment.Top; return e; }
                    FrameworkElement Sub(FrameworkElement e) { e.Margin = new Thickness(1, size * 0.5, 0, 0); e.VerticalAlignment = VerticalAlignment.Bottom; return e; }
                    FrameworkElement node = t switch
                    {
                        "⟦" => Frac(0, 1),
                        "⟦m" => new StackPanel { Orientation = Orientation.Horizontal, Children = { Field(0, size), Frac(1, 2) } },
                        "⟦√" => Root(0),
                        "⟦∛" => Root(0, T("3", size * 0.6, Ink, font: "Consolas")),
                        "⟦ˣ√" => Root(1, Field(0, size * 0.6)),
                        "⟦^" => Sup(Field(0, size * 0.7)),
                        "⟦10" => new StackPanel { Orientation = Orientation.Horizontal, Children = { T("10", size, Ink, font: "Consolas"), Sup(Field(0, size * 0.7)) } },
                        "⟦e" => new StackPanel { Orientation = Orientation.Horizontal, Children = { T("e", size, Ink, font: "Consolas"), Sup(Field(0, size * 0.7)) } },
                        "⟦log" => new StackPanel { Orientation = Orientation.Horizontal, Children = { T("log", size, Ink, font: "Consolas"), Sub(Field(0, size * 0.7)), T("(", size, Ink, font: "Consolas"), Field(1, size), T(")", size, Ink, font: "Consolas") } },
                        "⟦abs" => new Border { Child = Field(0, size), BorderBrush = Theme.Brush(Ink), BorderThickness = new Thickness(1.2, 0, 1.2, 0), Padding = new Thickness(2, 0, 2, 0) },
                        "⟦rec" => Field(0, size),
                        _ => T(t, size, Ink, font: "Consolas"),
                    };
                    row.Children.Add(node);
                    i = bEnd;
                }
                else
                {
                    var label = Label.TryGetValue(t, out var l) ? l : t;
                    bool dot = rec && (i == start || i == end - 1);
                    FrameworkElement el;
                    if (InExp(i)) { var tb = T(label, size * 0.7, Ink, font: "Consolas"); tb.VerticalAlignment = VerticalAlignment.Top; el = tb; }
                    else if (dot) el = new StackPanel { Children = { T("·", size * 0.6, Ink), T(label, size, Ink, font: "Consolas") }, Margin = new Thickness(0, -size * 0.5, 0, 0) };
                    else el = T(label, size, Ink, font: "Consolas");
                    row.Children.Add(Tap(el, i + 1));
                }
            }
            if (showCaret && cursor == end) row.Children.Add(Caret());
            if (start == end) row.Children.Add(new Rectangle { Width = 8, Height = size * 0.8, Stroke = Theme.Brush(Ink), StrokeThickness = 1, StrokeDashArray = [2, 1], Margin = new Thickness(1, 0, 1, 0) });
            return row;
        }

        var all = HRow();
        if (prefix.Length > 0) all.Children.Add(T(prefix, ExprSize, Ink, font: "Consolas"));
        all.Children.Add(Range(0, tokens.Count, false, ExprSize));
        if (s["tail"] is JsonValue tail) all.Children.Add(T(S(tail), ExprSize, Ink, font: "Consolas"));
        // Keep the caret in view: right-align when the expression is wider than the screen.
        return new ScrollViewer
        {
            Content = all, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled, MinHeight = 34,
        };
    }

    private static FrameworkElement Center(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }

    // ---- results ----

    private const double ResultSize = 22;

    private static FrameworkElement Stack(FrameworkElement top, FrameworkElement bottom) => new StackPanel
    {
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0),
        Children = { Center(top), new Rectangle { Height = 1.5, Fill = Theme.Brush(Ink), HorizontalAlignment = HorizontalAlignment.Stretch }, Center(bottom) },
    };

    private static TextBlock R(string s, double size = ResultSize) => T(s, size, Ink, font: "Consolas");

    private static FrameworkElement Result(JsonNode o, bool line, CalcEngine engine)
    {
        var row = HRow();
        switch (S(o["t"]))
        {
            case "num":
                row.Children.Add(R(S(o["m"])));
                if (o["e"] is JsonValue e) { row.Children.Add(R("×10")); var sup = R(S(e), 13); sup.VerticalAlignment = VerticalAlignment.Top; row.Children.Add(sup); }
                return row;
            case "frac":
                if (B(o["line"]) || line)
                {
                    var c = (JsonObject)o.DeepClone();
                    c["line"] = true;
                    return R(engine.OutText(c));
                }
                if (B(o["neg"])) row.Children.Add(R("−"));
                if (S(o["w"]) is { Length: > 0 } w && w != "0") row.Children.Add(R(w));
                row.Children.Add(Stack(R(S(o["n"]), 17), R(S(o["d"]), 17)));
                return row;
            case "nat":
            {
                var top = HRow();
                var terms = o["terms"] as JsonArray ?? [];
                bool pi = B(o["pi"]);
                for (int i = 0; i < terms.Count; i++)
                {
                    double c = D(terms[i]!["c"]), r = D(terms[i]!["r"]);
                    var sign = c < 0 ? "−" : i > 0 ? "+" : "";
                    double ac = Math.Abs(c);
                    var txt = sign + (ac != 1 || (r == 1 && !pi) ? ac.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
                    if (txt.Length > 0) top.Children.Add(R(txt, 17));
                    if (r > 1)
                    {
                        top.Children.Add(R("√", 17));
                        top.Children.Add(new Border { Child = R(r.ToString(System.Globalization.CultureInfo.InvariantCulture), 17), BorderBrush = Theme.Brush(Ink), BorderThickness = new Thickness(0, 1.2, 0, 0) });
                    }
                    if (pi) top.Children.Add(R("π", 17));
                }
                if (B(o["neg"])) row.Children.Add(R("−"));
                double d = D(o["d"]);
                row.Children.Add(d > 1 ? Stack(top, R(S(o["d"]), 17)) : top);
                return row;
            }
            case "rec":
            {
                if (B(o["neg"])) row.Children.Add(R("−"));
                row.Children.Add(R(S(o["int"]) + "." + S(o["pre"])));
                var per = S(o["per"]);
                for (int i = 0; i < per.Length; i++)
                {
                    bool dot = i == 0 || i == per.Length - 1;
                    row.Children.Add(dot ? new StackPanel { Margin = new Thickness(0, -10, 0, 0), Children = { Center(R("·", 12)), R(per[i].ToString()) } } : R(per[i].ToString()));
                }
                return row;
            }
            case "fact":
            {
                var f = o["f"] as JsonArray ?? [];
                for (int i = 0; i < f.Count; i++)
                {
                    row.Children.Add(R((i > 0 ? "×" : "") + S(f[i]![0]), 18));
                    if (D(f[i]![1]) > 1) { var sup = R(S(f[i]![1]), 11); sup.VerticalAlignment = VerticalAlignment.Top; row.Children.Add(sup); }
                }
                if (o["rest"] is JsonValue rest) row.Children.Add(R($"×({S(rest)})", 18));
                return row;
            }
            case "lines":
            {
                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
                foreach (var l in o["lines"] as JsonArray ?? []) { var t = R(S(l), 15); t.HorizontalAlignment = HorizontalAlignment.Right; col.Children.Add(t); }
                return col;
            }
            default:
                return R(S(o["s"]));
        }
    }

    // ---- STAT editor and TABLE ----

    private static FrameworkElement StatEditor(JsonObject s, CalcEngine engine, Action<string> press)
    {
        var cols = engine.StatCols(s);
        var st = s["stat"]!;
        var rows = st["rows"] as JsonArray ?? [];
        int r0 = (int)D(st["r"]), c0 = (int)D(st["c"]);
        int first = Math.Max(0, Math.Min(r0 - 1, rows.Count - 2));
        string Cell(int r, string c)
        {
            if (r >= rows.Count || rows[r] is not JsonArray row) return "";
            var v = c == "x" ? row[0] : c == "y" ? row[1] : row[2];
            return v is null ? "" : engine.OutText(engine.NumOut(v.GetValue<double>(), s["setup"]!));
        }
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        foreach (var _ in cols) g.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < cols.Count; c++) Put(g, Centered(cols[c] == "f" ? "FREQ" : cols[c].ToUpperInvariant(), 12), c + 1, 0);
        for (int i = 0; i < 3; i++)
        {
            int r = first + i;
            Put(g, T((r + 1).ToString(), 9, Ink), 0, i + 1);
            for (int c = 0; c < cols.Count; c++)
            {
                bool on = r == r0 && c == c0;
                var t = T(Cell(r, cols[c]), 12, on ? Lcd : Ink, font: "Consolas");
                t.HorizontalAlignment = HorizontalAlignment.Right;
                Put(g, new Border { Child = t, Background = on ? Theme.Brush(Ink) : null, Padding = new Thickness(2, 0, 2, 0) }, c + 1, i + 1);
            }
        }
        FrameworkElement bottom = (s["tokens"] as JsonArray)?.Count > 0 ? Expression(s, engine, press) : T(Cell(r0, cols.ElementAtOrDefault(c0) ?? "x"), 15, Ink, font: "Consolas");
        bottom.HorizontalAlignment = HorizontalAlignment.Right;
        return new StackPanel { Children = { g, bottom } };
    }

    private static FrameworkElement TableView(JsonObject s, CalcEngine engine)
    {
        var rows = engine.TableRows(s);
        var t = s["table"]!;
        int r0 = (int)D(t["r"]), c0 = (int)D(t["c"]);
        int first = Math.Max(0, Math.Min(r0 - 1, rows.Count - 3));
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(g, Centered("X", 12), 1, 0);
        Put(g, Centered("F(X)", 12), 2, 0);
        for (int i = 0; i < 3 && first + i < rows.Count; i++)
        {
            int r = first + i;
            Put(g, T((r + 1).ToString(), 9, Ink), 0, i + 1);
            var (x, y) = rows[r];
            for (int c = 0; c < 2; c++)
            {
                bool on = r == r0 && c == c0;
                var tb = T(c == 0 ? x : y, 12, on ? Lcd : Ink, font: "Consolas");
                tb.HorizontalAlignment = HorizontalAlignment.Right;
                Put(g, new Border { Child = tb, Background = on ? Theme.Brush(Ink) : null, Padding = new Thickness(2, 0, 2, 0) }, c + 1, i + 1);
            }
        }
        var cur = r0 < rows.Count ? (c0 == 0 ? rows[r0].X : rows[r0].Y) : "";
        var bottom = T(cur, 15, Ink, font: "Consolas");
        bottom.HorizontalAlignment = HorizontalAlignment.Right;
        return new StackPanel { Children = { g, bottom } };
    }

    private static void Put(Grid g, FrameworkElement e, int c, int r) { Grid.SetColumn(e, c); Grid.SetRow(e, r); g.Children.Add(e); }
}
