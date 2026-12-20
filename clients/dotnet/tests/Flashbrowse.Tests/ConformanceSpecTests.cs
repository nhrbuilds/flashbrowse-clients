using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C36 to C41: the generated surface files, the pin, and packaging.</summary>
[TestFixture]
public sealed class ConformanceSpecTests
{
    /// <summary>The subcommands the native CLI defines.</summary>
    private static readonly string[] Commands =
    {
        "mcp", "open", "act", "dump", "bench", "setup", "doctor", "stats", "update", "close",
    };

    /// <summary>C36: spec/cli-flags.json matches the binary.</summary>
    [Test]
    public void C36TheCliSurfaceMatchesTheBinary()
    {
        string binary = Support.RequireBinary();
        JsonObject spec = JsonNode.Parse(File.ReadAllText(
            Path.Combine(Support.RepoRoot(), "spec", "cli-flags.json")))!.AsObject();

        JsonObject global = spec["global"]!.AsObject();
        AssertSurface(binary, null, global);
        foreach (string command in Commands)
        {
            AssertSurface(binary, command, spec["commands"]![command]!.AsObject());
        }

        string version = Run(binary, new[] { "--version" }).Trim();
        Assert.That(version, Is.EqualTo(spec["version"]!.GetValue<string>()));
    }

    /// <summary>C37: spec/tool-surface.json matches the server.</summary>
    [Test]
    public async Task C37TheToolSurfaceMatchesTheServer()
    {
        string binary = Support.RequireBinary();
        JsonObject spec = JsonNode.Parse(File.ReadAllText(
            Path.Combine(Support.RepoRoot(), "spec", "tool-surface.json")))!.AsObject();

        await using RawJsonRpc rpc = new(binary);
        JsonObject initialize = await rpc.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = spec["requested_protocol_version"]!.GetValue<string>(),
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "flashbrowse-tests", ["version"] = "1.0.0" },
        });
        string negotiated = initialize["protocolVersion"]!.GetValue<string>();
        Assert.That(negotiated, Is.EqualTo(spec["protocol_version"]!.GetValue<string>()));
        Assert.That(
            initialize["serverInfo"]!["name"]!.GetValue<string>(),
            Is.EqualTo(spec["server_info"]!["name"]!.GetValue<string>()));
        Assert.That(
            initialize["serverInfo"]!["version"]!.GetValue<string>(),
            Is.EqualTo(spec["server_info"]!["version"]!.GetValue<string>()));
        await rpc.NotifyAsync("notifications/initialized", null);

        JsonArray collected = new();
        string? cursor = null;
        do
        {
            JsonObject page = await rpc.RequestAsync(
                "tools/list",
                cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor });
            foreach (JsonNode? tool in page["tools"]!.AsArray())
            {
                collected.Add(tool!.DeepClone());
            }
            cursor = page["nextCursor"]?.GetValue<string>();
        }
        while (!string.IsNullOrEmpty(cursor));

        JsonArray expected = spec["tools"]!.AsArray();
        Assert.That(collected.Count, Is.EqualTo(expected.Count), "the server lists a different number of tools");
        foreach (JsonNode? expectedTool in expected)
        {
            string name = expectedTool!["name"]!.GetValue<string>();
            JsonNode actual = collected.FirstOrDefault(
                tool => string.Equals(tool!["name"]!.GetValue<string>(), name, StringComparison.Ordinal))
                ?? throw new AssertionException($"the server no longer lists the tool {name}");
            Assert.That(actual["description"]?.GetValue<string>(), Is.EqualTo(expectedTool["description"]?.GetValue<string>()),
                $"{name} has a different description");
            Assert.That(
                actual["inputSchema"]?.ToJsonString(),
                Is.EqualTo(expectedTool["inputSchema"]?.ToJsonString()),
                $"{name} has a different input schema");
        }
    }

    /// <summary>C38: the pin is the published release, and every client copy matches.</summary>
    [Test]
    public void C38ThePinIsThePublishedRelease()
    {
        string root = Support.RepoRoot();
        byte[] rootPin = File.ReadAllBytes(Path.Combine(root, "pins", "native.json"));
        byte[] bundled = Pin.ReadBundledBytes();
        Assert.That(bundled, Is.EqualTo(rootPin), "the bundled pin differs from the repository pin");

        Pin pin = Pin.Parse(rootPin);
        Assert.That(pin.Tag, Is.EqualTo("v" + pin.Version));
        Assert.That(pin.Repository, Is.EqualTo("nhrbuilds/flashbrowse"));
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (Asset asset in pin.Assets)
        {
            Assert.That(asset.Os, Is.AnyOf("linux", "macos", "windows"));
            Assert.That(asset.Arch, Is.AnyOf("x86_64", "aarch64"));
            Assert.That(asset.Sha256, Does.Match("^[0-9a-f]{64}$"), $"{asset.Name} has a malformed archive digest");
            Assert.That(asset.BinarySha256, Does.Match("^[0-9a-f]{64}$"), $"{asset.Name} has a malformed executable digest");
            Assert.That(asset.Size, Is.GreaterThan(1000), $"{asset.Name} has a suspicious length");
            names.Add(asset.Name);
        }
        Assert.That(pin.Assets, Has.Count.EqualTo(5));
        Assert.That(names, Has.Count.EqualTo(5));
    }

    /// <summary>C39: every flag in the spec is reachable from the client.</summary>
    [Test]
    public void C39EverySpecFlagIsReachable()
    {
        string path = Path.Combine(Support.RepoRoot(), "spec", "cli-flags.json");
        JsonObject spec = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

        // --help and --version belong to the binary itself rather than to a
        // typed option, and RunAsync passes them through verbatim; every other
        // flag has to be reachable from a typed option.
        HashSet<string> globalFlags = SpecFlags(spec["global"]!.AsObject());
        globalFlags.Remove("--help");
        globalFlags.Remove("--version");
        foreach (string command in Commands)
        {
            HashSet<string> expected = new(globalFlags, StringComparer.Ordinal);
            HashSet<string> commandFlags = SpecFlags(spec["commands"]![command]!.AsObject());
            commandFlags.Remove("--help");
            expected.UnionWith(commandFlags);
            HashSet<string> rendered = TypedSurface.FlagsFor(command);
            Assert.That(
                rendered.Except(expected).ToList(),
                Is.Empty,
                $"{command} renders flags the binary does not accept");
            Assert.That(
                expected.Except(rendered).ToList(),
                Is.Empty,
                $"{command} cannot render every flag of the spec");
        }
    }

    /// <summary>C40: the package ships its types.</summary>
    [Test]
    public void C40ThePackageShipsItsTypes()
    {
        string assembly = typeof(FlashbrowseClient).Assembly.Location;
        string documentation = Path.ChangeExtension(assembly, ".xml");
        Assert.That(File.Exists(documentation), Is.True, "the package was built without its documentation file");

        string text = File.ReadAllText(documentation);
        HashSet<string> documented = new(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, "<member name=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(5)))
        {
            // Signature suffixes and generic arity markers differ between the
            // documentation form and reflection, so both sides are compared on
            // the member's path alone.
            documented.Add(Normalise(match.Groups[1].Value));
        }
        Assert.That(documented, Is.Not.Empty, "the documentation file lists no members");

        List<string> missing = new();
        foreach (Type type in typeof(FlashbrowseClient).Assembly.GetExportedTypes())
        {
            string prefix = Normalise(type.FullName!.Replace('+', '.'));
            if (!documented.Contains("T:" + prefix))
            {
                missing.Add("T:" + prefix);
            }
            foreach (System.Reflection.MemberInfo member in type.GetMembers(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            {
                string? kind = member switch
                {
                    System.Reflection.ConstructorInfo constructor => constructor.GetParameters().Length == 0 ? null : "M:" + prefix + ".#ctor(",
                    System.Reflection.MethodInfo { IsSpecialName: false } method => "M:" + prefix + "." + method.Name + "(",
                    System.Reflection.PropertyInfo { IsSpecialName: false } property => "P:" + prefix + "." + property.Name,
                    System.Reflection.FieldInfo { IsSpecialName: false } field => "F:" + prefix + "." + field.Name,
                    System.Reflection.EventInfo @event => "E:" + prefix + "." + @event.Name,
                    _ => null,
                };
                if (kind is not null && !documented.Contains(Normalise(kind)))
                {
                    missing.Add(kind);
                }
            }
        }
        Assert.That(missing, Is.Empty, "the public surface has members without documentation");
    }

    /// <summary>C41: the console script forwards and propagates.</summary>
    [Test]
    public void C41TheCommandForwardsAndPropagates()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_BIN"] = Support.FakePath();
        environment["FLASHBROWSE_FAKE_RECORD"] = record;
        environment["FLASHBROWSE_FAKE_MODE"] = "record";

        int code = RunTool(environment, new[] { "--engine", "firefox", "open", "example.com" });
        Assert.That(code, Is.Zero, "the passthrough exited non-zero");
        Assert.That(Support.LastArgv(record).Take(4), Is.EqualTo(new[] { "--engine", "firefox", "open", "example.com" }));

        int refused = RunTool(environment, new[] { "update" });
        Assert.That(refused, Is.EqualTo(1), "update without --check was not refused");
        Assert.That(Support.Invocations(record), Has.Count.EqualTo(1), "a refused update still spawned the binary");

        Dictionary<string, string> failing = new(environment, StringComparer.Ordinal)
        {
            ["FLASHBROWSE_FAKE_MODE"] = "fail",
        };
        Assert.That(RunTool(failing, new[] { "--version" }), Is.EqualTo(3), "the child's exit code was not propagated");
    }

    /// <summary>The contract and this suite must agree, case by case.</summary>
    [Test]
    public void TheContractIsFullyImplemented()
    {
        JsonObject contract = JsonNode.Parse(File.ReadAllText(
            Path.Combine(Support.RepoRoot(), "spec", "conformance.json")))!.AsObject();
        string directory = Path.Combine(Support.RepoRoot(), "clients", "dotnet", "tests", "Flashbrowse.Tests");
        string source = string.Join(
            "\n",
            Directory.GetFiles(directory, "*Tests.cs").Select(File.ReadAllText));
        List<string> missing = new();
        foreach (JsonNode? oneCase in contract["cases"]!.AsArray())
        {
            string id = oneCase!["id"]!.GetValue<string>();
            if (!Regex.IsMatch(source, @"\b(ID)\w+\(" .Replace("ID", id)))
            {
                missing.Add(id);
            }
        }
        Assert.That(missing, Is.Empty, "conformance cases with no test");
    }

    /// <summary>Reduces a documentation id or a reflected name to a comparable path.</summary>
    /// <param name="name">The name to reduce.</param>
    /// <returns>The path, without generic arity or a signature.</returns>
    private static string Normalise(string name)
    {
        int signature = name.IndexOf('(', StringComparison.Ordinal);
        string path = signature >= 0 ? name[..signature] : name;
        return Regex.Replace(path, "`+[0-9]+", string.Empty);
    }

    /// <summary>Compares one command's parsed --help output with the committed file.</summary>
    /// <param name="binary">The binary to ask.</param>
    /// <param name="command">The command, or <see langword="null"/> for the global surface.</param>
    /// <param name="expected">The committed description of that command.</param>
    private static void AssertSurface(string binary, string? command, JsonObject expected)
    {
        string help = Run(binary, command is null ? new[] { "--help" } : new[] { command, "--help" });
        List<Flag> parsed = ParseFlags(Section(help, "Options"));
        JsonArray committed = expected["flags"]!.AsArray();
        List<string> parsedNames = parsed.Select(flag => flag.Name).ToList();
        List<string> committedNames = committed.Select(flag => flag!["name"]!.GetValue<string>()).ToList();
        string label = command ?? "the global surface";
        Assert.That(parsedNames, Is.EqualTo(committedNames), $"{label} lists different flags");

        for (int index = 0; index < parsed.Count; index++)
        {
            JsonObject entry = committed[index]!.AsObject();
            Assert.That(
                parsed[index].PossibleValues,
                Is.EqualTo(entry["possible_values"]!.AsArray().Select(value => value!.GetValue<string>()).ToList()),
                $"{label}: {parsed[index].Name} accepts different values");
            Assert.That(
                parsed[index].OptionalValue,
                Is.EqualTo(entry["optional_value"]!.GetValue<bool>()),
                $"{label}: {parsed[index].Name} changed its optional value");
            Assert.That(
                parsed[index].TakesValue,
                Is.EqualTo(entry["value"] is not null),
                $"{label}: {parsed[index].Name} changed whether it takes a value");
        }
    }

    /// <summary>Returns the flag names a committed command description lists.</summary>
    /// <param name="description">The command's description.</param>
    /// <returns>The flag names.</returns>
    private static HashSet<string> SpecFlags(JsonObject description) =>
        description["flags"]!.AsArray()
            .Select(flag => flag!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Returns one section of a clap help page.</summary>
    /// <param name="help">The help text.</param>
    /// <param name="wanted">The section's heading.</param>
    /// <returns>The section's body.</returns>
    private static string Section(string help, string wanted)
    {
        StringBuilder body = new();
        bool inside = false;
        foreach (string line in help.Split('\n'))
        {
            Match heading = Regex.Match(line, "^([A-Z][A-Za-z ]+):\\s*$");
            if (heading.Success)
            {
                inside = string.Equals(heading.Groups[1].Value, wanted, StringComparison.Ordinal);
                continue;
            }
            if (inside)
            {
                body.AppendLine(line.TrimEnd('\r'));
            }
        }
        return body.ToString();
    }

    /// <summary>Parses clap's long help option blocks, as the spec generator does.</summary>
    /// <param name="section">The Options section.</param>
    /// <returns>One record per flag.</returns>
    private static List<Flag> ParseFlags(string section)
    {
        List<Flag> flags = new();
        Flag? current = null;
        List<string> body = new();

        void Finish()
        {
            if (current is null)
            {
                return;
            }
            foreach (string raw in body)
            {
                Match meta = Regex.Match(raw, "^\\[(env|default|possible values):\\s*(.*)\\]$");
                if (!meta.Success)
                {
                    continue;
                }
                string value = meta.Groups[2].Value;
                if (meta.Groups[1].Value == "possible values")
                {
                    current.PossibleValues = value.Split(',')
                        .Select(item => item.Trim())
                        .Where(item => item.Length > 0)
                        .ToList();
                }
            }
            flags.Add(current);
            current = null;
            body = new List<string>();
        }

        foreach (string line in section.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            int indent = trimmed.Length - trimmed.TrimStart(' ').Length;
            Match header = Regex.Match(trimmed.Trim(), "^(-[A-Za-z], )?(--[A-Za-z0-9-]+)(.*)$");
            if (header.Success && indent > 0 && indent <= 8)
            {
                Finish();
                string tail = header.Groups[3].Value.Trim();
                bool takesValue = Regex.IsMatch(tail, "[<\\[]([A-Z_]+)[>\\]]");
                current = new Flag
                {
                    Name = header.Groups[2].Value,
                    TakesValue = takesValue,
                    OptionalValue = tail.Contains("[=", StringComparison.Ordinal),
                };
                continue;
            }
            if (current is not null)
            {
                body.Add(trimmed.Trim());
            }
        }
        Finish();
        return flags;
    }

    /// <summary>Runs a command and returns its standard output.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>Its standard output.</returns>
    private static string Run(string executable, string[] arguments)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.Environment["NO_COLOR"] = "1";
        startInfo.Environment["CLICOLOR"] = "0";
        startInfo.Environment["TERM"] = "dumb";
        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, $"{executable} {string.Join(' ', arguments)} failed: {error}");
        return output;
    }

    /// <summary>Runs the installed console command.</summary>
    /// <param name="environment">Its environment.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>Its exit code.</returns>
    private static int RunTool(Dictionary<string, string> environment, string[] arguments)
    {
        ProcessStartInfo startInfo = new(Support.ToolPath())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        foreach (KeyValuePair<string, string> entry in environment)
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }
        using Process process = Process.Start(startInfo)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>One parsed flag.</summary>
    private sealed class Flag
    {
        /// <summary>Gets or sets the flag's name.</summary>
        internal string Name { get; set; } = string.Empty;

        /// <summary>Gets or sets a value indicating whether the flag takes a value.</summary>
        internal bool TakesValue { get; set; }

        /// <summary>Gets or sets a value indicating whether the value is optional.</summary>
        internal bool OptionalValue { get; set; }

        /// <summary>Gets or sets the values the binary accepts.</summary>
        internal List<string> PossibleValues { get; set; } = new();
    }
}
