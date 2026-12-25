using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace DgmCourseStudioManager;

/// <summary>What a child process said: whether it ran, its exit code, and every line it printed.</summary>
public sealed class ScriptResult
{
    public bool Ran;
    public int ExitCode = -1;
    public List<string> OutputLines = new();
    public string Detail = "";

    /// <summary>It ran and nothing failed: exit 0, and no FAIL line in what it printed.</summary>
    public bool RanClean => Ran && ExitCode == 0 && !OutputLines.Any(line => line.Contains("FAIL"));

    /// <summary>
    /// The reason the child gave, as one line. PowerShell writes a thrown error as a record: the
    /// message first, then a blank line, then "At <file> char:", the snippet with its "+" and "~~~"
    /// markers, CategoryInfo and FullyQualifiedErrorId - and it wraps long lines, so the plain last
    /// line is usually a fragment of the noise rather than the reason the person needs. Walk back over
    /// the trailing noise, then join the message lines that sit above it.
    /// </summary>
    public string LastLine
    {
        get
        {
            var stripped = OutputLines.Select(Text).ToList();
            int index = stripped.Count - 1;
            while (index >= 0 && IsNoise(stripped[index])) index--;
            if (index < 0) return "";
            int start = index;
            while (start > 0 && !IsNoise(stripped[start - 1])) start--;
            var parts = stripped.Skip(start).Take(index - start + 1).Select(text => text.Trim()).Where(text => text.Length > 0).ToList();
            return string.Join(" ", parts);
        }
    }

    static string Text(string line) => line.StartsWith("ERR ") ? line.Substring(4) : line;

    static bool IsNoise(string text) =>
        text.Trim().Length == 0
        || text.StartsWith("At ")
        || text.StartsWith("+")
        || text.StartsWith("~")
        || text.Contains("char:")
        || text.Contains("CategoryInfo")
        || text.Contains("FullyQualifiedErrorId");
}

/// <summary>
/// Runs the repo's Tools scripts as child processes and streams their output into the window's log,
/// live. The window never re-implements a converter, a validator or an installer: every action here
/// is a script a person could run themselves. PowerShell is started the way this project's scripts
/// are written for - Windows PowerShell, NoProfile, ExecutionPolicy Bypass - and node runs directly,
/// because Unity and the asset exporter need node on PATH, not a wrapped shell.
/// </summary>
public sealed class ScriptRunner
{
    public Action<string> Log = _ => { };
    Process? _child;
    readonly object _gate = new();

    /// <summary>
    /// PowerShell 5.1, which is what every script here is written for. The executable sits in
    /// WindowsPowerShell\v1.0 on some installs and in System32\WindowsPowerShell on others, so both
    /// are tried before falling back to the name on PATH.
    /// </summary>
    public static string PowerShellExe
    {
        get
        {
            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\WINDOWS";
            foreach (var candidate in new[]
            {
                Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
                Path.Combine(systemRoot, "System32", "WindowsPowerShell", "powershell.exe"),
            })
            {
                if (File.Exists(candidate)) return candidate;
            }
            return "powershell.exe";
        }
    }

    /// <summary>
    /// A Windows PowerShell process that reads its own script file, not a -Command string: bash eats $
    /// and backslashes inside PowerShell command strings, and a script that builds paths must be read
    /// as a file. See docs/AI_PROJECT_GUIDE.md for the same rule.
    /// </summary>
    public ScriptResult RunPowerShell(string scriptPath, IEnumerable<string> arguments) =>
        Run(PowerShellExe, new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath }.Concat(arguments));

    /// <summary>A direct process: node, Unity, explorer.</summary>
    public ScriptResult Run(string fileName, IEnumerable<string> arguments)
    {
        var result = new ScriptResult();
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = Path.GetFullPath(Path.GetDirectoryName(fileName) ?? Environment.CurrentDirectory),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        try
        {
            var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) { result.OutputLines.Add(e.Data); Log(e.Data); } };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) { result.OutputLines.Add("ERR " + e.Data); Log("ERR " + e.Data); } };
            lock (_gate) _child = process;
            if (!process.Start())
            {
                result.Detail = "the process would not start";
                return result;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            result.ExitCode = process.ExitCode;
            result.Ran = true;
        }
        catch (Exception error)
        {
            result.Detail = error.Message;
            Log("could not run " + fileName + ": " + error.Message);
        }
        finally
        {
            lock (_gate) _child = null;
        }
        return result;
    }

    /// <summary>
    /// A process the window does not wait for: the Course Editor server. The window stays open while
    /// the editor serves localhost, and the child is the editor's own launcher.
    /// </summary>
    public void RunDetached(string fileName, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            var process = new Process { StartInfo = info };
            process.Start();
            lock (_gate) _child = process;
        }
        catch (Exception error)
        {
            Log("could not open the editor: " + error.Message);
        }
    }

    /// <summary>
    /// A web page, opened through the shell so the person's browser takes it. Scripts and Unity are
    /// started with UseShellExecute off; a URL needs the shell, not a child process.
    /// </summary>
    public void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            Log("opened " + url);
        }
        catch (Exception error)
        {
            Log("could not open " + url + ": " + error.Message);
        }
    }

    /// <summary>Kill the script this window started. Anything it already wrote stays on disk.</summary>
    public void Cancel()
    {
        Process? process;
        lock (_gate) process = _child;
        if (process == null) { Log("nothing is running."); return; }
        try
        {
            process.Kill(entireProcessTree: true);
            Log("killed the running script.");
        }
        catch (Exception error)
        {
            Log("could not kill it: " + error.Message);
        }
    }

    /// <summary>Windows PowerShell as the plan names it, so a person can paste the command itself.</summary>
    public static string ShowCommandLine(string scriptPath, IEnumerable<string> arguments)
    {
        var builder = new StringBuilder("powershell.exe -NoProfile -ExecutionPolicy Bypass -File ");
        builder.Append('"').Append(scriptPath).Append('"');
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            builder.Append(argument.Contains(' ') ? '"' + argument + '"' : argument);
        }
        return builder.ToString();
    }

    /// <summary>The Steam library folders, the same way the loader manager finds a game it is not told about.</summary>
    public static List<string> SteamCommonFolders()
    {
        var folders = new List<string>();
        foreach (var hiveName in new[] { @"SOFTWARE\Valve\Steam", @"SOFTWARE\WOW6432Node\Valve\Steam" })
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64).OpenSubKey(hiveName);
            if (key == null) continue;
            var steamPath = key.GetValue("SteamPath") as string;
            if (string.IsNullOrEmpty(steamPath)) continue;
            var common = Path.Combine(steamPath!, "steamapps", "common");
            if (Directory.Exists(common) && !folders.Contains(common, StringComparer.OrdinalIgnoreCase)) folders.Add(common);
        }
        return folders;
    }
}
