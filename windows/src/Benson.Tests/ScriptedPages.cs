using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Errands;

namespace Benson.Tests;

/// <summary>
/// A browser with one shop in it, which answers as the page agent does. No page is fetched, and no web view is needed. The
/// Mac's tests load the same shop into a real one.
/// </summary>
internal sealed class ScriptedPages : IWebPages
{
    public List<ScriptedPage> Made { get; } = [];
    public int TimesForgotten { get; private set; }
    /// <summary>What the browser is told to run in every page.</summary>
    public string Script { get; private set; } = string.Empty;

    public IWebPage Make(IWebPageOwner owner, string script)
    {
        Script = script;
        var page = new ScriptedPage(owner);
        lock (Made) Made.Add(page);
        return page;
    }

    public Task ForgetEverythingAsync()
    {
        TimesForgotten++;
        return Task.CompletedTask;
    }
}

internal sealed class ScriptedPage(IWebPageOwner owner) : IWebPage
{
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _values = new() { ["e1"] = "", ["e4"] = "" };
    private int _documents;
    private Uri? _address, _shown;

    public string Title { get; private set; } = "Mugs";
    public string CartButton { get; private set; } = "Add to cart";
    /// <summary>What the shop says after an order. Null: nothing was ordered.</summary>
    public string? Thanks { get; private set; }
    public string Password => _values["e4"];
    public bool IsClosed { get; private set; }
    public bool WasStopped { get; private set; }
    /// <summary>It changes all the time, so it never comes to rest.</summary>
    public bool IsRestless { get; set; }
    /// <summary>What Return would press in the field with the cursor.</summary>
    public (string Label, bool IsSearch) Sends { get; set; } = ("", false);
    /// <summary>Where the form of the shop goes, as the page tells it.</summary>
    public string GoesTo { get; set; } = "";
    /// <summary>What is typed there is only looked up.</summary>
    public bool IsSearch { get; set; }
    /// <summary>The buttons are in a form that posts, and this tells which. Null: they are in none.</summary>
    public string? Form { get; set; }
    /// <summary>The button for the cart says the same after a press.</summary>
    public bool KeepsItsButtons { get; set; }
    /// <summary>It does not say what a press would send.</summary>
    public bool IsMute { get; set; }
    /// <summary>What the task said it had typed, each time it asked what a press would send.</summary>
    public List<string> Told { get; } = [];
    public int TimesEntered { get; private set; }
    /// <summary>What happens between the question what Return would press and the press.</summary>
    public Action? AfterSends { get; set; }
    /// <summary>Every address it was told to open.</summary>
    public List<string> Loads { get; } = [];
    /// <summary>Where the button for the cart leads when it is a link for a new window. The agent stops such a link and tells.</summary>
    public string? OpensNew { get; set; }
    /// <summary>What the agent was told, one after the other.</summary>
    public List<string> Calls { get; } = [];
    /// <summary>What was typed, and the host of the page that got it.</summary>
    public List<(string Host, string Text)> Typed { get; } = [];

    public Uri? Address { get { lock (_lock) return _address; } }
    public bool IsLoading => false;

    public void Load(Uri address)
    {
        lock (_lock) Loads.Add(address.AbsoluteUri);
        if (!owner.MayGo(address.AbsoluteUri, isMainFrame: true)) return;
        Show(address);
    }

    /// <summary>The page is there, however it came.</summary>
    public void Show(Uri address)
    {
        lock (_lock) (_address, _shown, _documents) = (address, address, _documents + 1);
        owner.WentTo(address);
    }

    /// <summary>It is on its way there and the old page still shows. A web view gives the new address already.</summary>
    public void HeadFor(Uri address)
    {
        lock (_lock) _address = address;
    }

    /// <summary>It gives itself another address, and is still the same page.</summary>
    public void Rename(Uri address)
    {
        lock (_lock) (_address, _shown) = (address, address);
    }

    public void GoBack() { }
    public void StopLoading() => WasStopped = true;
    public void Dispose() => IsClosed = true;

    public async Task<string?> RunAsync(string body)
    {
        await Task.Yield();
        if (body.EndsWith(ErrandPage.WhatSends, StringComparison.Ordinal))
        {
            string answer = IsRead(body) ? Says(Sends.Label, _values["e1"], sends: true, Sends.IsSearch, []) : "another page";
            AfterSends?.Invoke();
            return answer;
        }
        if (body.EndsWith(ErrandPage.WhatPresses, StringComparison.Ordinal))
        {
            if (!IsRead(body)) return "another page";
            string typed = body.Split('\n')[1].Split("typed = ", 2)[1].TrimEnd(';');
            lock (_lock) Told.Add(typed);
            if (IsMute) throw new WebPageException("the page did not answer");
            // The buttons of the shop stand in no form, so what the task has typed waits there until its field is empty.
            string[] waits = [.. JsonNode.Parse(typed)!.AsArray().Select(static one => (string)one![0]!).Where(id => _values.GetValueOrDefault(id) is { Length: > 0 })];
            return Says("", string.Join(", ", waits.Select(id => _values[id])), waits.Length > 0, IsSearch && waits.Length > 0, IsSearch ? waits : []);
        }
        if (body.EndsWith(ErrandPage.PressEnter, StringComparison.Ordinal))
        {
            if (!IsRead(body)) return "another page";
            TimesEntered++;
            return null;
        }
        string[] told = body.Split('\n')[0]["const cmd = ".Length..].TrimEnd(';').Split(", message = ", 2);
        string cmd = JsonSerializer.Deserialize<string>(told[0])!;
        lock (_lock) Calls.Add(cmd);
        if (cmd == "settle" && IsRestless) return await new TaskCompletionSource<string?>().Task;
        try { return new JsonObject { ["ok"] = true, ["result"] = Do(cmd, JsonNode.Parse(told[1])!.AsObject()) }.ToJsonString(); }
        catch (InvalidOperationException ex) { return new JsonObject { ["ok"] = false, ["error"] = new JsonObject { ["message"] = ex.Message } }.ToJsonString(); }
    }

    private string Says(string label, string text, bool sends, bool isSearch, string[] searched) => new JsonObject
    {
        ["label"] = label, ["text"] = text, ["sends"] = sends, ["search"] = isSearch, ["several"] = false, ["to"] = GoesTo, ["posts"] = Form is not null, ["form"] = Form ?? "", ["others"] = "", ["searched"] = new JsonArray([.. searched.Select(static id => (JsonNode)id)])
    }.ToJsonString();

    /// <summary>The script names the page it is for, and stops in every other.</summary>
    private bool IsRead(string body)
    {
        lock (_lock) return body.StartsWith($"const read = \"d{_documents}\";\n", StringComparison.Ordinal);
    }

    private JsonObject Do(string cmd, JsonObject told)
    {
        lock (_lock)
        {
            string document = $"d{_documents}", id = (string?)told["id"] ?? string.Empty;
            if (cmd is "click" or "type" or "select" && (string?)told["docId"] != document) throw new InvalidOperationException("the page has changed");
            switch (cmd)
            {
                case "snapshot":
                    return new JsonObject
                    {
                        ["docId"] = document, ["url"] = _shown!.AbsoluteUri, ["title"] = Title,
                        ["elements"] = new JsonArray(
                            Control("e1", "textbox", "Name", _values["e1"]), Control("e2", "button", CartButton), Control("e3", "button", "Place order"), Control("e4", "textbox", "Password"))
                    };
                case "readText": return new JsonObject { ["url"] = _shown!.AbsoluteUri, ["text"] = $"Blue mug\nR120, in stock{(Thanks is null ? "" : "\n" + Thanks)}" };
                case "click":
                    if (id == "e2" && OpensNew is { } elsewhere) return new JsonObject { ["openURL"] = elsewhere };
                    if (id == "e2") (Title, CartButton) = ("Cart", KeepsItsButtons ? CartButton : "In your cart");
                    if (id == "e3") Thanks = $"Thank you, {_values["e1"]}";
                    return [];
                case "type":
                    if (id == "e4") throw new InvalidOperationException("this is a password field");
                    _values[id] = (string)told["text"]!;
                    Typed.Add((_shown!.Host, _values[id]));
                    return [];
                default: return [];
            }
        }
    }

    private static JsonObject Control(string id, string role, string name, string? value = null)
    {
        var control = new JsonObject { ["id"] = id, ["role"] = role, ["name"] = name, ["rect"] = new JsonArray(0, 0, 100, 30) };
        if (value is not null) control["value"] = value;
        return control;
    }
}
