namespace WMT.Core.Ini;

/// <summary>
/// Handles the TunerStudio INI conditional directives (#if/#elif/#else/#endif/#set/#unset/#define).
/// Which branch is live depends on host-supplied symbols (CELSIUS, LAMBDA, NARROW_BAND_EGO ...),
/// exactly as TunerStudio does it, so the decoded offsets match the firmware/tune in use.
/// </summary>
public static class IniPreprocessor
{
    /// <summary>Symbols the host always defines and the INI cannot #unset (TunerStudio sets INI_VERSION_2).</summary>
    static readonly string[] Sticky = ["INI_VERSION_2"];

    sealed class Frame { public bool Parent, Taken, Active; }

    public static IEnumerable<string> Process(IEnumerable<string> lines, IEnumerable<string> hostSymbols)
    {
        var syms = new HashSet<string>(hostSymbols, StringComparer.Ordinal);
        foreach (var s in Sticky) syms.Add(s);
        var stack = new Stack<Frame>();
        bool active = true;

        foreach (var line in lines)
        {
            var raw = line.TrimEnd('\r', '\n');      // INIs and source files may use Windows line endings; a stray CR must never break a directive or a value
            var t = raw.TrimStart();
            if (!t.StartsWith('#')) { if (active) yield return raw; continue; }

            var (dir, arg) = SplitDirective(t);
            switch (dir)
            {
                case "#if":
                {
                    bool c = active && syms.Contains(arg);
                    stack.Push(new Frame { Parent = active, Taken = c, Active = c });
                    active = c;
                    break;
                }
                case "#elif":
                {
                    var f = stack.Peek();
                    bool c = f.Parent && !f.Taken && syms.Contains(arg);
                    f.Taken |= c; f.Active = c; active = c;
                    break;
                }
                case "#else":
                {
                    var f = stack.Peek();
                    bool c = f.Parent && !f.Taken;
                    f.Taken = true; f.Active = c; active = c;
                    break;
                }
                case "#endif":
                    stack.Pop();
                    active = stack.Count == 0 || stack.Peek().Active;
                    break;
                case "#set":
                case "#define":
                    if (active) syms.Add(arg);
                    break;
                case "#unset":
                    if (active && Array.IndexOf(Sticky, arg) < 0) syms.Remove(arg);
                    break;
                // #error (e.g. "Megatune cannot be used with MS3") is deliberately ignored.
            }
        }
        if (stack.Count != 0) throw new FormatException("Unbalanced #if/#endif in INI.");
    }

    static (string dir, string arg) SplitDirective(string t)
    {
        int semi = t.IndexOf(';');
        if (semi >= 0) t = t[..semi];
        var parts = t.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
        return (parts[0], parts.Length > 1 ? parts[1].Trim().Split(' ', '\t')[0] : "");
    }
}
