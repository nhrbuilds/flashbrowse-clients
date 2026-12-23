using System.Globalization;

namespace Flashbrowse;

/// <summary>
/// Renders one command's arguments, in the order the native CLI documents.
/// </summary>
/// <remarks>
/// Global flags are rendered first and the command word follows them, because
/// the binary accepts its global options only before the command.
/// </remarks>
internal static class Arguments
{
    /// <summary>The engines the native CLI accepts.</summary>
    internal static readonly string[] Engines = { "chrome", "chromium", "firefox" };

    /// <summary>The Chromium variants the native CLI accepts.</summary>
    internal static readonly string[] ChromeVariants = { "shell", "full" };

    /// <summary>The resource policies the native CLI accepts.</summary>
    internal static readonly string[] ResourcePolicies = { "agent-default", "text-only", "full-render" };

    /// <summary>The stealth profiles the native CLI accepts.</summary>
    internal static readonly string[] StealthProfiles = { "host-native", "windows" };

    /// <summary>The log formats the native CLI accepts.</summary>
    internal static readonly string[] LogFormats = { "text", "json" };

    /// <summary>The tree formats the native CLI accepts.</summary>
    internal static readonly string[] TreeFormats = { "text", "compact" };

    /// <summary>The dump formats the native CLI accepts.</summary>
    internal static readonly string[] DumpFormats = { "markdown", "axtree", "axtree-nested", "raw", "fidelity" };

    /// <summary>The actions the native CLI accepts.</summary>
    internal static readonly string[] BrowserActions =
    {
        "click", "tap", "double_click", "right_click", "drag_and_drop",
        "fill", "hover", "press_key", "scroll", "select", "upload",
    };

    /// <summary>Renders the flags that go before every command word.</summary>
    /// <param name="options">The client's options.</param>
    /// <returns>The global arguments.</returns>
    internal static List<string> Global(FlashbrowseOptions options)
    {
        List<string> args = new(16);
        AddChoice(args, "--engine", options.Engine, Engines, e => e switch
        {
            Engine.Chrome => "chrome",
            Engine.Chromium => "chromium",
            Engine.Firefox => "firefox",
            _ => null,
        });
        AddValue(args, "--chrome-path", options.ChromePath);
        AddValue(args, "--firefox-path", options.FirefoxPath);
        AddChoice(args, "--chrome-variant", options.ChromeVariant, ChromeVariants, v => v switch
        {
            ChromeVariant.Shell => "shell",
            ChromeVariant.Full => "full",
            _ => null,
        });
        AddChoice(args, "--resource-policy", options.ResourcePolicy, ResourcePolicies, p => p switch
        {
            ResourcePolicy.AgentDefault => "agent-default",
            ResourcePolicy.TextOnly => "text-only",
            ResourcePolicy.FullRender => "full-render",
            _ => null,
        });
        AddValue(args, "--wss-ca-file", options.WssCaFile);
        if (options.WssInsecure)
        {
            args.Add("--wss-insecure");
        }
        if (options.TextOnly)
        {
            args.Add("--text-only");
        }
        if (options.FullRender)
        {
            args.Add("--full-render");
        }
        AddChoice(args, "--stealth-profile", options.StealthProfile, StealthProfiles, p => p switch
        {
            StealthProfile.HostNative => "host-native",
            StealthProfile.Windows => "windows",
            _ => null,
        });
        // An explicit boolean only reaches the browser in the joined form, so
        // the value is always spelled out: --no-sandbox=false keeps it on.
        if (options.NoSandbox.TryGet(out bool sandbox))
        {
            args.Add("--no-sandbox=" + (sandbox ? "true" : "false"));
        }
        if (options.AllowFile.TryGet(out bool allowFile))
        {
            args.Add("--allow-file=" + (allowFile ? "true" : "false"));
        }
        if (options.AllowLinkLocal.TryGet(out bool allowLinkLocal))
        {
            args.Add("--allow-link-local=" + (allowLinkLocal ? "true" : "false"));
        }
        AddChoice(args, "--tree-format", options.TreeFormat, TreeFormats, f => f switch
        {
            TreeFormat.Text => "text",
            TreeFormat.Compact => "compact",
            _ => null,
        });
        if (options.Verbose)
        {
            args.Add("--verbose");
        }
        AddChoice(args, "--log-format", options.LogFormat, LogFormats, f => f switch
        {
            LogFormat.Text => "text",
            LogFormat.Json => "json",
            _ => null,
        });
        return args;
    }

    /// <summary>Renders the flags that shape a rendered tree.</summary>
    /// <param name="options">The tree options.</param>
    /// <param name="args">The list to append to.</param>
    /// <returns>The same list.</returns>
    internal static List<string> Tree(TreeOptions options, List<string> args)
    {
        if (options.Geometry)
        {
            args.Add("--geometry");
        }
        AddInt(args, "--max-depth", options.MaxDepth);
        AddInt(args, "--target", options.Target);
        AddValue(args, "--out", options.Out);
        return Outline(options, args);
    }

    /// <summary>Renders the outline flags, which are the only tree flags an act accepts.</summary>
    /// <param name="options">The outline options.</param>
    /// <param name="args">The list to append to.</param>
    /// <returns>The same list.</returns>
    internal static List<string> Outline(OutlineOptions options, List<string> args)
    {
        AddInt(args, "--auto-outline-tokens", options.AutoOutlineTokens);
        AddValue(args, "--section", options.Section);
        AddInt(args, "--page", options.Page);
        if (options.Outline)
        {
            args.Add("--outline");
        }
        return args;
    }

    /// <summary>Renders one <c>open</c> command's arguments.</summary>
    /// <param name="url">The URL to open.</param>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Open(string url, OpenOptions options)
    {
        List<string> args = new() { "open", url };
        AddValue(args, "--session-id", options.SessionId);
        AddValue(args, "--cdp-url", options.CdpUrl);
        AddValue(args, "--bidi-url", options.BidiUrl);
        AddValue(args, "--user-data-dir", options.UserDataDir);
        return Tree(options, args);
    }

    /// <summary>Renders one <c>act</c> command's arguments.</summary>
    /// <param name="actionId">The action id, which goes positionally.</param>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Act(int actionId, ActOptions options)
    {
        List<string> args = new() { "act", actionId.ToString(CultureInfo.InvariantCulture) };
        AddSafeValue(args, "--session-id", options.SessionId);
        AddChoice(args, "--action", options.Action, BrowserActions, a => a switch
        {
            BrowserAction.Click => "click",
            BrowserAction.Tap => "tap",
            BrowserAction.DoubleClick => "double_click",
            BrowserAction.RightClick => "right_click",
            BrowserAction.DragAndDrop => "drag_and_drop",
            BrowserAction.Fill => "fill",
            BrowserAction.Hover => "hover",
            BrowserAction.PressKey => "press_key",
            BrowserAction.Scroll => "scroll",
            BrowserAction.Select => "select",
            BrowserAction.Upload => "upload",
            _ => null,
        });
        AddValue(args, "--value", options.Value);
        return Outline(options, args);
    }

    /// <summary>Renders one <c>dump</c> command's arguments.</summary>
    /// <param name="url">The URL to extract from.</param>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Dump(string url, DumpOptions options)
    {
        List<string> args = new() { "dump", url };
        AddChoice(args, "--format", options.Format, DumpFormats, f => f switch
        {
            DumpFormat.Markdown => "markdown",
            DumpFormat.AxTree => "axtree",
            DumpFormat.AxTreeNested => "axtree-nested",
            DumpFormat.Raw => "raw",
            DumpFormat.Fidelity => "fidelity",
            _ => null,
        });
        AddInt(args, "--min-words", options.MinWords);
        if (options.NoPrune)
        {
            args.Add("--no-prune");
        }
        if (options.Strict)
        {
            args.Add("--strict");
        }
        return Tree(options, args);
    }

    /// <summary>Renders one <c>bench</c> command's arguments.</summary>
    /// <param name="urls">The URLs to benchmark.</param>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Bench(IReadOnlyList<string> urls, BenchOptions options)
    {
        List<string> args = new() { "bench" };
        args.AddRange(urls);
        if (options.Geometry)
        {
            args.Add("--geometry");
        }
        return args;
    }

    /// <summary>Renders one <c>setup</c> command's arguments.</summary>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Setup(SetupOptions options)
    {
        List<string> args = new() { "setup" };
        AddChoice(args, "--chrome", options.Chrome, ChromeVariants, v => v switch
        {
            ChromeVariant.Shell => "shell",
            ChromeVariant.Full => "full",
            _ => null,
        });
        if (options.Force)
        {
            args.Add("--force");
        }
        return args;
    }

    /// <summary>Renders one <c>doctor</c> command's arguments.</summary>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Doctor(DoctorOptions options)
    {
        List<string> args = new() { "doctor" };
        if (options.Json)
        {
            args.Add("--json");
        }
        return args;
    }

    /// <summary>Renders one <c>stats</c> command's arguments.</summary>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Stats(StatsOptions options)
    {
        List<string> args = new() { "stats" };
        AddInt(args, "--limit", options.Limit);
        if (options.Json)
        {
            args.Add("--json");
        }
        return args;
    }

    /// <summary>Renders one <c>close</c> command's arguments.</summary>
    /// <param name="sessionId">The session to stop, or <see langword="null"/> for none.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Close(string? sessionId)
    {
        List<string> args = new() { "close" };
        AddSafeValue(args, "--session-id", sessionId);
        return args;
    }

    /// <summary>Renders one <c>mcp</c> command's arguments.</summary>
    /// <param name="options">The command's options.</param>
    /// <returns>The command and its arguments, without the global flags.</returns>
    internal static List<string> Mcp(McpOptions options)
    {
        List<string> args = new() { "mcp" };
        AddValue(args, "--cdp-url", options.CdpUrl);
        AddValue(args, "--bidi-url", options.BidiUrl);
        AddValue(args, "--user-data-dir", options.UserDataDir);
        AddValue(args, "--storage-state-root", options.StorageStateRoot);
        AddValue(args, "--file-root", options.FileRoot);
        return args;
    }

    /// <summary>
    /// Appends a flag and an optional value, joining them when the value could
    /// read as a flag itself: an empty value, or one that starts with a dash.
    /// </summary>
    /// <param name="args">The list to append to.</param>
    /// <param name="flag">The flag's name.</param>
    /// <param name="value">The value, if one is set.</param>
    private static void AddValue(List<string> args, string flag, Option<string> value)
    {
        if (value.TryGet(out string? text) && text is not null)
        {
            AddSafeValue(args, flag, text);
        }
    }

    /// <summary>Appends a flag and a value that is always written.</summary>
    /// <param name="args">The list to append to.</param>
    /// <param name="flag">The flag's name.</param>
    /// <param name="value">The value.</param>
    private static void AddSafeValue(List<string> args, string flag, string? value)
    {
        if (value is null)
        {
            return;
        }
        if (value.Length == 0 || value[0] == '-')
        {
            args.Add(flag + "=" + value);
            return;
        }
        args.Add(flag);
        args.Add(value);
    }

    /// <summary>Appends an integer flag and its value.</summary>
    /// <param name="args">The list to append to.</param>
    /// <param name="flag">The flag's name.</param>
    /// <param name="value">The value, if one is set.</param>
    private static void AddInt(List<string> args, string flag, Option<int> value)
    {
        if (value.TryGet(out int number))
        {
            AddSafeValue(args, flag, number.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Appends a flag whose value the binary constrains to a set, refusing a
    /// value it would reject before anything is spawned.
    /// </summary>
    /// <typeparam name="TEnum">The option's type.</typeparam>
    /// <param name="args">The list to append to.</param>
    /// <param name="flag">The flag's name.</param>
    /// <param name="value">The value, if one is set.</param>
    /// <param name="allowed">Every value the binary accepts.</param>
    /// <param name="render">Maps a value onto its spelling.</param>
    /// <exception cref="ArgumentException">The value is not one the binary accepts.</exception>
    private static void AddChoice<TEnum>(
        List<string> args,
        string flag,
        TEnum? value,
        IReadOnlyList<string> allowed,
        Func<TEnum, string?> render)
        where TEnum : struct, Enum
    {
        if (value is null)
        {
            return;
        }
        string? wire = render(value.Value);
        if (wire is null)
        {
            throw new ArgumentException(
                $"{flag.TrimStart('-').Replace('-', '_')} must be one of {string.Join(", ", allowed)}; " +
                $"received \"{value.Value}\"");
        }
        AddSafeValue(args, flag, wire);
    }
}
