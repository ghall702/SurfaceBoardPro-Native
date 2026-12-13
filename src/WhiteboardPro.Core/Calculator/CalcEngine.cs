using System.Text.Json.Nodes;
using Jint;

namespace WhiteboardPro.Core.Calculator;

/// <summary>
/// The website's Casio fx-85GT PLUS engine (engine.ts, bundled to engine.js by tools/calc-engine), run with
/// Jint. The state is the same JSON the website broadcasts as <c>{ t: "calc", view }</c>, so the teacher's
/// calculator and every pupil's stay identical. Calls are serialised (Jint isn't thread-safe).
/// </summary>
public sealed class CalcEngine
{
    private static readonly Lazy<string> Source = new(() =>
    {
        using var s = typeof(CalcEngine).Assembly.GetManifestResourceStream("WhiteboardPro.Calculator.engine.js")
            ?? throw new InvalidOperationException("engine.js is missing from the build");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    private readonly Engine _js;
    private readonly object _gate = new();

    public CalcEngine()
    {
        _js = new Engine(o => o.LimitRecursion(400).TimeoutInterval(TimeSpan.FromSeconds(5)));
        _js.Execute(Source.Value);
        _js.Execute("""
            function __call(name, args) {
              const r = CalcEngine[name](...JSON.parse(args));
              return r === undefined ? "null" : JSON.stringify(r);
            }
            function __get(name) { return JSON.stringify(CalcEngine[name]); }
            """);
        Keys = (JsonArray)Get("ALL_KEYS");
        TopKeys = (JsonArray)Get("TOP_KEYS");
        FnKeys = (JsonArray)Get("FN_KEYS");
        NumKeys = (JsonArray)Get("NUM_KEYS");
        Arity = ((JsonObject)Get("ARITY")).ToDictionary(kv => kv.Key, kv => (int)kv.Value!.GetValue<double>());
    }

    public JsonArray Keys { get; }
    public JsonArray TopKeys { get; }
    public JsonArray FnKeys { get; }
    public JsonArray NumKeys { get; }
    public IReadOnlyDictionary<string, int> Arity { get; }

    private JsonNode Get(string name)
    {
        lock (_gate) return JsonNode.Parse(_js.Invoke("__get", name).AsString())!;
    }

    /// <summary>Calls an exported engine function with JSON arguments; returns its JSON result (null for undefined/null).</summary>
    public JsonNode? Call(string fn, params JsonNode?[] args)
    {
        var json = new JsonArray(args.Select(a => a?.DeepClone()).ToArray()).ToJsonString();
        string result;
        lock (_gate) result = _js.Invoke("__call", fn, json).AsString();
        return JsonNode.Parse(result);
    }

    public JsonObject Initial() => (JsonObject)Call("initialState")!;

    /// <summary>One key press by "george" (the teacher) or "pupil".</summary>
    public JsonObject Press(JsonObject state, string keyId, string by = "george") => (JsonObject)Call("press", state, keyId, by)!;

    public bool IsCalcState(JsonNode? view) => view is JsonObject && Call("isCalcState", view)?.GetValue<bool>() == true;

    /// <summary>The state with the keystroke log emptied (the panel's Clear).</summary>
    public static JsonObject ClearKeys(JsonObject state)
    {
        var c = (JsonObject)state.DeepClone();
        c["keys"] = new JsonArray();
        return c;
    }

    // View helpers used by the on-screen calculator.
    public JsonObject? MenuView(JsonObject s) => Call("menuView", s) as JsonObject;
    public int CursorIndex(JsonObject s) => (int)(Call("cursorIndex", s)?.GetValue<double>() ?? 0);
    public string OutText(JsonNode o) => Call("outText", o)?.GetValue<string>() ?? "";
    public JsonObject NumOut(double v, JsonNode setup, int? eng = null) => (JsonObject)Call("numOut", v, setup, eng)!;
    public JsonObject? TemplateBounds(JsonArray tokens, int start) => Call("templateBounds", tokens, start) as JsonObject;
    public List<(int From, int To)> FieldsOf(JsonObject bounds) =>
        ((JsonArray)Call("fieldsOf", bounds)!).Select(f => ((int)f![0]!.GetValue<double>(), (int)f[1]!.GetValue<double>())).ToList();
    public List<string> StatCols(JsonObject s) => ((JsonArray)Call("statCols", s)!).Select(x => x!.GetValue<string>()).ToList();
    public List<(string X, string Y)> TableRows(JsonObject s) =>
        ((JsonArray)Call("tableRows", s)!).Select(r => (r![0]!.ToString(), r[1]!.ToString())).ToList();
}
