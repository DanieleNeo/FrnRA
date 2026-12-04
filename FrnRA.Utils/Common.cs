using FrnRA.Common;
using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace FrnRA.Utils
{
    public class Common
    {

        public static string ApplicationPath { get; private set; } = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;

        public static string ApplicationVersion { get; private set; } = Assembly.GetExecutingAssembly().GetName().Version!.ToString();

        public static byte[] ConvertTgzToZip(byte[] tgzBytes, CompressionLevel compressionLevel)
        {
            using var tgzStream = new MemoryStream(tgzBytes);
            using var gzip = new GZipStream(tgzStream, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);

            using var zipStream = new MemoryStream();
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                TarEntry? entry;
                int i = 0;
                string prefixToRemove = "";
                while ((entry = tar.GetNextEntry()) != null)
                {
                    if (i++ == 0)
                        prefixToRemove = entry.Name;

                    if (entry.EntryType != TarEntryType.RegularFile)
                        continue;

                    var fileName = entry.Name.Replace(prefixToRemove, "");
                    if (string.IsNullOrWhiteSpace(fileName))
                        continue;
                    if (fileName.Contains("FRNClient"))
                        fileName = "FRNClient";
                    var zipEntry = zip.CreateEntry(fileName, compressionLevel);

                    var tarStream = entry.DataStream!;
                    using var zipEntryStream = zipEntry.Open();
                    tarStream.CopyTo(zipEntryStream);
                }
            }

            return zipStream.ToArray();
        }

        public static FrnInstanceConfig GetNodeConfig(string File)
        {
            try
            {
                var yaml = System.IO.File.ReadAllText(File);

                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(CamelCaseNamingConvention.Instance)
                    .Build();

                return deserializer.Deserialize<FrnInstanceConfig>(yaml);
            }
            catch (Exception ex)
            {
                Logger.Log(Logger.eLog.ERROR, "Errore durante la lettura del file di configurazione", ex);
            }
            return null;
        }
    }
}
