using System.Globalization;

namespace Sonicast.Cli;

/// <summary>
/// Minimal hand-written argument parser: one command, positional values, and <c>--option [values...]</c>.
/// An option collects every following token up to the next <c>--option</c>, so lists need no fixed arity.
/// </summary>
internal sealed class ParsedArgs
{
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _consumed = new(StringComparer.OrdinalIgnoreCase);

    private ParsedArgs(string command, List<string> positionals)
    {
        Command = command;
        Positionals = positionals;
    }

    public string Command { get; }

    public IReadOnlyList<string> Positionals { get; }

    public static ParsedArgs Parse(IReadOnlyList<string> args)
    {
        var command = args.Count > 0 ? args[0].ToLowerInvariant() : "help";
        var positionals = new List<string>();
        var result = new ParsedArgs(command, positionals);
        List<string>? current = null;
        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal) && token.Length > 2)
            {
                var name = token[2..];
                string? inline = null;
                var eq = name.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    inline = name[(eq + 1)..];
                    name = name[..eq];
                }

                if (!result._options.TryGetValue(name, out current))
                {
                    current = [];
                    result._options[name] = current;
                }

                if (inline is not null)
                {
                    current.Add(inline);
                }
            }
            else if (current is not null)
            {
                current.Add(token);
            }
            else
            {
                positionals.Add(token);
            }
        }

        return result;
    }

    public bool Has(string name)
    {
        _consumed.Add(name);
        return _options.ContainsKey(name);
    }

    /// <summary>All values of an option; comma-separated values are split.</summary>
    public IReadOnlyList<string> Values(string name)
    {
        _consumed.Add(name);
        if (!_options.TryGetValue(name, out var values))
        {
            return [];
        }

        var list = new List<string>();
        foreach (var v in values)
        {
            foreach (var part in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                list.Add(part);
            }
        }

        return list;
    }

    public string? Single(string name)
    {
        var values = Values(name);
        if (values.Count > 1)
        {
            throw new UsageException($"--{name} takes a single value.");
        }

        return values.Count == 1 ? values[0] : null;
    }

    public double? Number(string name, double min, double max)
    {
        var text = Single(name);
        if (text is null)
        {
            if (Has(name))
            {
                throw new UsageException($"--{name} requires a value.");
            }

            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || double.IsNaN(value) ||
            value < min || value > max)
        {
            throw new UsageException($"--{name} must be a number between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
        }

        return value;
    }

    /// <summary>Throws when an option was given that the command never read (typo protection).</summary>
    public void RejectUnknownOptions()
    {
        foreach (var name in _options.Keys)
        {
            if (!_consumed.Contains(name))
            {
                throw new UsageException($"Unknown option --{name} for '{Command}'.");
            }
        }
    }
}
