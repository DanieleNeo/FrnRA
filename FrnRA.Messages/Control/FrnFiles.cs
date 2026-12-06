using FrnRA.Common;
using FrnRA.Utils;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Messages.Control
{
    public class FrnFiles
    {

        public enum eCompressionMode
        {
            NONE,
            ZIP,
            GZIP,
            DEFLATE,
            LZMA
        }

        public byte[] Data { get; set; }

        public eCompressionMode CompressionMode { get; set; }

        public static async Task<FrnFiles> Create(string Path, string[] Files, eCompressionMode Compressor)
        {
            try
            {

                Logger.Log(Logger.eLog.DEBUG, "Inizio creazione FRNFiles");

                if (Files.Length == 0)
                {
                    Logger.Log(Logger.eLog.WARNING, "Nessun file da inserire in FRNFiles");
                    return null;
                }

                using (var input = new MemoryStream())
                using (var output = new MemoryStream())
                {
                    using (var zipArchive = new ZipArchive(input, ZipArchiveMode.Create))
                    {
                        foreach (var file in Files)
                        {
                            var entry = zipArchive.CreateEntry(file, CompressionLevel.NoCompression);
                            using (var f = File.OpenRead(System.IO.Path.Combine(Path, file)))
                            using (var entryStream = entry.Open())
                            {
                                Logger.Log(Logger.eLog.DEBUG, "Inserimento file {0}", file);
                                await f.CopyToAsync(entryStream);
                            }
                        }
                    }

                    byte[] tmp = null;
                    using (var input2 = new MemoryStream(input.ToArray()))
                    {

                        switch (Compressor)
                        {
                            case eCompressionMode.NONE:
                                tmp = input.ToArray();
                                break;

                            case eCompressionMode.GZIP:
                                using (var gs = new GZipStream(output, System.IO.Compression.CompressionMode.Compress))
                                {
                                    await input2.CopyToAsync(gs);
                                }
                                tmp = output.ToArray();
                                Logger.Log(Logger.eLog.DEBUG, "Compressione GZIP applicata [{0}] -> [{1}] bytes, salvato {2} %", input2.Length, tmp.Length, 100 * tmp.Length / input2.Length);
                                break;

                            case eCompressionMode.DEFLATE:
                                using (var gs = new DeflateStream(output, System.IO.Compression.CompressionMode.Compress))
                                {
                                    await input2.CopyToAsync(gs);
                                }
                                tmp = output.ToArray();
                                Logger.Log(Logger.eLog.DEBUG, "Compressione DEFLATE applicata [{0}] -> [{1}] bytes, salvato {2} %", input2.Length, tmp.Length, 100 * tmp.Length / input2.Length);
                                break;

                            case eCompressionMode.LZMA:
                                string message;
                                var ret = LZMA.Encode(input2, output, out message);
                                if (ret)
                                {
                                    tmp = output.ToArray();
                                    Logger.Log(Logger.eLog.DEBUG, "Compressione LZMA applicata [{0}] -> [{1}] bytes, salvato {2} %", input2.Length, tmp.Length, 100 * tmp.Length / input2.Length);
                                }
                                else
                                {
                                    Logger.Log(Logger.eLog.ERROR, "Si è verificato un errore durante la compressione LZMA " + message);
                                    tmp = input2.ToArray();
                                    Compressor = eCompressionMode.NONE;
                                }
                                break;
                        }
                    }

                    return new FrnFiles
                    {
                        CompressionMode = Compressor,
                        Data = tmp
                    };
                }
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore non gestito durante la creazione di FRNFiles", e);
            }
            return null;
        }

        public async Task<string> Save(string Folder, FrnClientKind kind)
        {

            string ptt = "";

            try
            {
                Logger.Log(Logger.eLog.DEBUG, "Creazione struttura FRN Client {0}", Folder);

                using (var input = new MemoryStream(Data))
                using (var output = new MemoryStream())
                {

                    switch (CompressionMode)
                    {
                        case eCompressionMode.NONE:
                            await input.CopyToAsync(output);
                            break;

                        case eCompressionMode.GZIP:
                            using (var gs2 = new GZipStream(input, System.IO.Compression.CompressionMode.Decompress))
                            {
                                byte[] buffer = new byte[0x400];
                                int count = gs2.Read(buffer, 0, buffer.Length);
                                while (count != 0)
                                {
                                    await output.WriteAsync(buffer, 0, count);
                                    count = await gs2.ReadAsync(buffer, 0, buffer.Length);
                                }
                            }
                            Logger.Log(Logger.eLog.DEBUG, "Decompressione GZIP applicata");
                            break;

                        case eCompressionMode.DEFLATE:

                            using (var gs2 = new DeflateStream(input, System.IO.Compression.CompressionMode.Decompress))
                            {
                                byte[] buffer = new byte[0x400];
                                int count = gs2.Read(buffer, 0, buffer.Length);
                                while (count != 0)
                                {
                                    await output.WriteAsync(buffer, 0, count);
                                    count = await gs2.ReadAsync(buffer, 0, buffer.Length);
                                }
                            }

                            Logger.Log(Logger.eLog.DEBUG, "Decompressione DEFLATE applicata");
                            break;

                        case eCompressionMode.LZMA:
                            string message;
                            var ret = LZMA.Decode(input, output, out message);
                            if (ret)
                            {
                                Logger.Log(Logger.eLog.DEBUG, "Decompressione LZMA applicata");
                            }
                            else
                            {
                                Logger.Log(Logger.eLog.ERROR, "Si è verificato un errore durante la decompressione LZMA " + message);
                            }
                            break;
                    }

                    if (!Directory.Exists(Folder))
                        Directory.CreateDirectory(Folder);

                    //File.WriteAllBytes("c:\\tmp\\prova2.zip", output.ToArray());

                    using (var zipArchive = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read))
                    {
                        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder)) + Path.DirectorySeparatorChar;
                        foreach (var entry in zipArchive.Entries)
                        {
                            var destinationPath = Path.GetFullPath(Path.Combine(Folder, entry.FullName).Replace("\\", "/"));
                            if (!destinationPath.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                                throw new InvalidDataException($"File esterno alla cartella di destinazione: {entry.FullName}");
                            var destinationDir = System.IO.Path.GetDirectoryName(destinationPath);
                            if (!Directory.Exists(destinationDir))
                                Directory.CreateDirectory(destinationDir);

                            var name = Path.GetFileName(destinationPath);
                            var isExecutable = kind == FrnClientKind.AlterFrn &&
                                (name.Equals("FRNClient", StringComparison.OrdinalIgnoreCase) ||
                                 name.Equals(FrnClientFiles.AlterExecutable, StringComparison.OrdinalIgnoreCase));
                            var isConfigFile = kind == FrnClientKind.AlterFrn && FrnClientFiles.IsAlterConfig(name);

                            if (isExecutable)
                                destinationPath = Path.Combine(destinationDir, FrnClientFiles.AlterExecutable);

                            if (isConfigFile)
                            {
                                destinationPath = Path.Combine(destinationDir, FrnClientFiles.AlterConfig);
                                if (FrnClientFiles.IsAlterConfig(name) &&
                                    !name.Equals(FrnClientFiles.AlterConfig, StringComparison.OrdinalIgnoreCase) &&
                                    zipArchive.Entries.Any(e => e.FullName.Replace('\\', '/').Equals(
                                        entry.FullName.Replace('\\', '/')[..^name.Length] + FrnClientFiles.AlterConfig, StringComparison.OrdinalIgnoreCase)))
                                    continue;
                                Logger.Log(Logger.eLog.DEBUG, "Modifica e scrittura {0}", destinationPath);
                                var editor = new FrnIniEditor(entry);
                                // sistemo e/o imposto il pid file per permettere l'avvio corretto su Linux in caso di più istanze
                                editor.UpsertPidFile(Path.Combine(Path.GetDirectoryName(destinationPath), "frnclient.pid"));
                                // estrae l'informazione ptt
                                editor.TryGetPttValue(out ptt);
                                editor.Save(destinationPath);
                            }
                            else
                            {
                                Logger.Log(Logger.eLog.DEBUG, "Scrittura {0}", destinationPath);
                                entry.ExtractToFile(destinationPath, true);
                            }

                            if (isExecutable)
                            {
                                if (!OperatingSystem.IsWindows())
                                    File.SetUnixFileMode(destinationPath, File.GetUnixFileMode(destinationPath) | UnixFileMode.UserExecute);
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(Logger.eLog.FATAL, "Errore non gestito durante la decompressione di FRNFiles", e);
                throw;
            }
            return ptt;
        }
    }
}
