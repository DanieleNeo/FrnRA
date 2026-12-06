using FrnRA.Common;
using FrnRA.Utils;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace FrnRA.Client;

internal static class FrnNetPackage
{
    public static async Task InstallAsync(byte[] compressed, string destination, CancellationToken cancellationToken)
    {
        var tgz = LZMA.Decode(compressed, out var error)
            ?? throw new InvalidDataException($"Pacchetto FrnNet LZMA non valido: {error}");
        var staging = Directory.CreateTempSubdirectory("frnra-frnnet-");
        try
        {
            ExtractTgz(tgz, staging.FullName);
            var installer = Path.Combine(staging.FullName, "install-frn.sh");
            if (!File.Exists(installer))
                throw new InvalidDataException("Il pacchetto FrnNet non contiene install-frn.sh alla radice.");

            var start = new ProcessStartInfo("bash") { WorkingDirectory = staging.FullName, UseShellExecute = false };
            foreach (var argument in new[] { installer, "--artifact", staging.FullName, "--install-dir", destination, "--ephemeral" })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossibile avviare install-frn.sh.");
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"install-frn.sh terminato con codice {process.ExitCode}.");
            if (!File.Exists(Path.Combine(destination, "frn.sh")) ||
                !File.Exists(Path.Combine(destination, FrnClientFiles.NetExecutable)))
                throw new InvalidDataException("Installazione FrnNet incompleta: mancano frn.sh o Frn.Console.");
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    internal static void ExtractTgz(byte[] tgz, string destination)
    {
        using var input = new MemoryStream(tgz);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        var root = Path.GetFullPath(destination);
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        while (tar.GetNextEntry() is { } entry)
        {
            var path = Path.GetFullPath(Path.Combine(root, entry.Name));
            if ((!string.Equals(path, root, StringComparison.Ordinal) && !path.StartsWith(prefix, StringComparison.Ordinal)) ||
                entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException($"Voce non valida nel pacchetto FrnNet: {entry.Name}");

            if (entry.EntryType == TarEntryType.Directory)
                Directory.CreateDirectory(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                entry.ExtractToFile(path, overwrite: false);
            }
        }
    }
}