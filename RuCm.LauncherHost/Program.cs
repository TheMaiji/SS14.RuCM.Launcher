using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace RuCm.LauncherHost;

internal static class Program
{
    internal sealed record Installed(long Sequence, string Version, string Directory, string? PreviousDirectory = null);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 1 || (args.Length == 1 && !IsGameUri(args[0])))
            return 2;

        var root = AppContext.BaseDirectory;
        try
        {
            // This lock lives outside the game data and is released on process loss.
            using var updateLock = await LockInstallation(Path.Combine(root, "launch.lock"));
            var statePath = Path.Combine(root, "current.json");
            var current = ReadInstalled(statePath);
            using var policyResource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Signal.UpdatePolicy");
            if (policyResource != null)
            {
                try
                {
                    var policy = JsonSerializer.Deserialize<UpdatePolicy>(policyResource)
                        ?? throw new InvalidDataException("Missing launcher update policy.");
                    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
                    if (await TryUpdate(root, statePath, current, policy, args, client, Start))
                        return 0;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or HttpRequestException or JsonException or FormatException or System.Security.Cryptography.CryptographicException
                    or ArgumentException or InvalidOperationException or KeyNotFoundException or OperationCanceledException
                    or System.ComponentModel.Win32Exception)
                {
                    WriteDiagnostic($"Launcher update unavailable ({error.GetType().Name}). Starting installed version.");
                }
            }

            return await StartInstalled(root, current, args);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or System.ComponentModel.Win32Exception)
        {
            WriteDiagnostic($"Launcher start failed ({error.GetType().Name}).");
            return 1;
        }
    }

    private static void WriteDiagnostic(string message)
    {
        // Messages contain fixed labels and exception types only.
        Console.Error.WriteLine(message);
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RuCM", "launcher", "logs");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "launcher-host.log");
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024)
                File.Move(path, path + ".old", overwrite: true);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<FileStream> LockInstallation(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 && attempt < 150)
            {
                await Task.Delay(500);
            }
        }
    }

    private static async Task<int> StartInstalled(string root, Installed current, string[] args)
    {
        try
        {
            using var process = Start(root, current.Directory, args);
            await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(2000));
            if (!process.HasExited || process.ExitCode == 0)
                return 0;
        }
        catch (System.ComponentModel.Win32Exception) when (current.PreviousDirectory != null) { }

        if (current.PreviousDirectory == null)
            return 1;

        WriteDiagnostic("The active launcher did not start. Starting the previous verified installation.");
        using var previous = Start(root, current.PreviousDirectory, args);
        return 0;
    }

    private static Installed ReadInstalled(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Install metadata is missing.");
        var value = JsonSerializer.Deserialize<Installed>(File.ReadAllBytes(path));
        if (value == null || value.Sequence < 0 || !Version.TryParse(value.Version, out _)
            || value.Directory != $"v{value.Sequence}"
            || (value.PreviousDirectory != null && !IsPreviousDirectory(value.PreviousDirectory, value.Sequence)))
            throw new InvalidDataException("Invalid installed launcher metadata.");
        return value;
    }

    private static bool IsPreviousDirectory(string directory, long sequence) =>
        directory.StartsWith('v') && long.TryParse(directory.AsSpan(1), out var previous)
        && previous >= 0 && previous < sequence && directory == $"v{previous}";

    private static bool IsGameUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme is "ss14" or "ss14s") && uri.Host.Length != 0 && uri.UserInfo.Length == 0;

    private static Process Start(string root, string version, string[] args, string? health = null)
    {
        var folder = Path.Combine(root, "versions", version);
        var start = new ProcessStartInfo(Path.Combine(folder, "SS14.Launcher.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = folder
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        start.Environment.Remove("RUCM_LAUNCH_HEALTH");
        if (health != null)
            start.Environment["RUCM_LAUNCH_HEALTH"] = health;
        return Process.Start(start) ?? throw new IOException("Launcher process did not start.");
    }

    internal static async Task<bool> TryUpdate(string root, string statePath, Installed current, UpdatePolicy policy,
        string[] args, HttpClient client, Func<string, string, string[], string, Process> start)
    {
        var endpoint = new Uri(policy.ManifestUrl);
        if (endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new InvalidDataException("Invalid launcher update endpoint.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var manifestBytes = await Fetch(client, endpoint, 64 * 1024, timeout.Token);
        var manifest = UpdatePackage.ReadManifest(manifestBytes, policy.PublicKey, DateTimeOffset.UtcNow);
        if (!UpdatePackage.IsNewer(manifest, current.Sequence, Version.Parse(current.Version)))
            return false;

        var versions = Path.Combine(root, "versions");
        var next = new Installed(manifest.Sequence, manifest.Version, $"v{manifest.Sequence}", current.Directory);
        var destination = Path.Combine(versions, next.Directory);
        var staging = Path.Combine(root, "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var health = Path.Combine(staging, "healthy");
        var package = Path.Combine(staging, "package.zip");
        var published = false;
        var committed = false;
        Process? candidate = null;
        FileStream? probeLease = null;
        try
        {
            using (var archive = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await Download(client, new Uri(endpoint, manifest.Package), archive, manifest.Size, timeout.Token);
                archive.Position = 0;
                UpdatePackage.VerifyAndExtract(archive, manifest, Path.Combine(staging, "payload"));
            }

            // An orphan from a crash is never reused. Install into a fresh directory only.
            if (Directory.Exists(destination))
                Directory.Delete(destination, recursive: true);
            Directory.Move(Path.Combine(staging, "payload"), destination);
            published = true;
            probeLease = new FileStream(Path.Combine(staging, "host.lease"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None);
            candidate = start(root, next.Directory, args, health);
            for (var i = 0; i < 75 && !candidate.HasExited && !File.Exists(health); i++)
                await Task.Delay(200);

            if (candidate.HasExited || !File.Exists(health))
                return false;

            var pendingState = Path.Combine(staging, "current.json");
            using (var file = new FileStream(pendingState, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, next);
                file.Flush(flushToDisk: true);
            }
            File.Move(pendingState, statePath, overwrite: true);
            committed = true;
            return true;
        }
        finally
        {
            if (!committed && candidate is { HasExited: false })
            {
                try
                {
                    candidate.Kill();
                    await candidate.WaitForExitAsync();
                }
                catch (InvalidOperationException) when (candidate.HasExited) { }
            }

            candidate?.Dispose();
            probeLease?.Dispose();
            if (!committed && published)
                TryDeleteDirectory(destination);
            TryDeleteDirectory(staging);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<byte[]> Fetch(HttpClient client, Uri uri, int limit, CancellationToken token)
    {
        using var output = new MemoryStream();
        await Download(client, uri, output, limit, token);
        return output.ToArray();
    }

    private static async Task Download(HttpClient client, Uri uri, Stream output, long limit, CancellationToken token)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("Update response exceeds its size limit.");

        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[65536];
        while (true)
        {
            var count = await input.ReadAsync(buffer, token);
            if (count == 0)
                return;
            if (count > limit - output.Length)
                throw new InvalidDataException("Update response exceeds its size limit.");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
    }
}
