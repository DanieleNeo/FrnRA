using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

public sealed class FrnIniEditor
{
    private readonly Encoding _encoding;
    private readonly List<string> _lines;

    // -----------------------------
    // Costruttore da file
    // -----------------------------
    public FrnIniEditor(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        _encoding = DetectEncodingFromFile(path);
        _lines = File.ReadAllLines(path, _encoding).ToList();
    }

    // -----------------------------
    // Costruttore da ZipArchiveEntry (solo lettura)
    // -----------------------------
    public FrnIniEditor(ZipArchiveEntry entry, Encoding? encoding = null)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));

        _encoding = encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        using var s = entry.Open();
        using var sr = new StreamReader(s, _encoding, detectEncodingFromByteOrderMarks: true);
        _lines = SplitLinesPreserveOrder(sr.ReadToEnd());
    }

    // -----------------------------
    // Save SEMPRE su filesystem
    // -----------------------------
    public void Save(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var sw = new StreamWriter(fs, _encoding);

        for (int i = 0; i < _lines.Count; i++)
        {
            sw.Write(_lines[i]);
            if (i < _lines.Count - 1)
                sw.Write('\n');   // newline Linux-friendly
        }
    }

    // ----------------------------------------------------------------------
    // Upsert
    // File in [System]
    // ----------------------------------------------------------------------
    public void UpsertPidFile(string newPidFileValue)
    {
        if (string.IsNullOrWhiteSpace(newPidFileValue))
            throw new ArgumentException("PidFile value is empty.", nameof(newPidFileValue));

        bool inSystem = false;
        bool pidHandled = false;
        int insertAt = -1;

        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];

            if (IsSectionHeader(line, out var section))
            {
                if (inSystem && !pidHandled)
                {
                    insertAt = i;
                    break;
                }

                inSystem = string.Equals(section, "System", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSystem) continue;

            if (IsKeyLine(line, "PidFile", includeCommented: true))
            {
                var indent = GetLeadingWhitespace(line);
                _lines[i] = $"{indent}PidFile={newPidFileValue}";
                pidHandled = true;
                break;
            }
        }

        if (!pidHandled)
        {
            if (!ContainsSection("System"))
            {
                _lines.Add("");
                _lines.Add("[System]");
                _lines.Add($"PidFile={newPidFileValue}");
            }
            else
            {
                if (insertAt < 0) insertAt = _lines.Count;
                _lines.Insert(insertAt, $"PidFile={newPidFileValue}");
            }
        }
    }

    // ----------------------------------------------------------------------
    // Estrazione PTT raw
    // ----------------------------------------------------------------------
    public bool TryGetPttValue(out string value)
    {
        value = string.Empty;
        bool inRadio = false;

        foreach (var line in _lines)
        {
            if (IsSectionHeader(line, out var section))
            {
                inRadio = string.Equals(section, "Radio", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inRadio || IsCommented(line))
                continue;

            if (TryParseKeyValue(line, out var key, out var val) &&
                string.Equals(key, "PTT", StringComparison.OrdinalIgnoreCase))
            {
                value = val;
                return true;
            }
        }

        return false;
    }

    // ======================================================================
    // Helpers
    // ======================================================================

    private bool ContainsSection(string sectionName)
    {
        foreach (var line in _lines)
            if (IsSectionHeader(line, out var s) &&
                string.Equals(s, sectionName, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool IsSectionHeader(string line, out string? sectionName)
    {
        sectionName = null;
        var t = line.Trim();
        if (t.Length >= 3 && t[0] == '[' && t[^1] == ']')
        {
            sectionName = t[1..^1].Trim();
            return true;
        }
        return false;
    }

    private static bool IsCommented(string line)
    {
        var t = line.TrimStart();
        return t.StartsWith("#") || t.StartsWith(";");
    }

    private static bool IsKeyLine(string line, string key, bool includeCommented)
    {
        var t = line.TrimStart();

        if (!includeCommented && (t.StartsWith("#") || t.StartsWith(";")))
            return false;

        if (includeCommented)
        {
            if (t.StartsWith("#")) t = t[1..].TrimStart();
            else if (t.StartsWith(";")) t = t[1..].TrimStart();
        }

        return t.StartsWith(key, StringComparison.OrdinalIgnoreCase) && t.Contains('=');
    }

    private static bool TryParseKeyValue(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;

        var t = line.Trim();
        int idx = t.IndexOf('=');
        if (idx <= 0) return false;

        key = t[..idx].Trim();
        value = t[(idx + 1)..].Trim();
        return true;
    }

    private static string GetLeadingWhitespace(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        return s[..i];
    }

    private static Encoding DetectEncodingFromFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 &&
            bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }

    private static List<string> SplitLinesPreserveOrder(string text)
    {
        var list = new List<string>();
        using var sr = new StringReader(text);
        string? line;
        while ((line = sr.ReadLine()) is not null)
            list.Add(line);
        return list;
    }
}
