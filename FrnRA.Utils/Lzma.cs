using SevenZip;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Utils
{
    public class LZMA
    {
        enum Key
        {
            Help1 = 0,
            Help2,
            Mode,
            Dictionary,
            FastBytes,
            LitContext,
            LitPos,
            PosBits,
            MatchFinder,
            EOS,
            StdIn,
            StdOut,
            Train
        };

        static bool GetNumber(string s, out Int32 v)
        {
            v = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9')
                    return false;
                v *= 10;
                v += (Int32)(c - '0');
            }
            return true;
        }

        public static byte[] Encode(byte[] data, out string Message)
        {
            using (var input = new MemoryStream(data))
                using (var output = new MemoryStream())
                {
                    if (Encode(input, output, out Message))
                    {
                        return output.ToArray();
                    }
                    else
                    {
                        return null;
                    }
                }
        }

        public static bool Encode(MemoryStream oInputStream, MemoryStream oOutputStream, out string Message)
        {
            return Encode(oInputStream, oOutputStream, out Message, 23);
        }

        public static bool Encode(MemoryStream oInputStream, MemoryStream oOutputStream, out string Message, int DictionarySize)
        {

            /*

            <!-- DIRETTIVE ALL'ENCODER LZMA -->
            <add key="CompressionMode" value="0"/>            <!-- FAST = 0, MAX = 1 -->
            <add key="DictionarySize" value="23"/>            <!-- MIN = 12, MAX = 30, DEFAULT = 23 (8 MB) -->
            <add key="FastBytes" value="128"/>                <!-- MIN = 5, MAX = 273, DEFAULT = 128 -->
            <add key="NumCyles" value="-1"/>                  <!-- DEFAULT = -1 -->
            <add key="LiteralContextBits" value="3"/>         <!-- MIN = 0, MAX = 8, DEFAULT = 3 -->
            <add key="LiteralPosBits" value="0"/>             <!-- MIN = 0, MAX = 4, DEFAULT = 0 -->
            <add key="NumPosBits" value="2"/>                 <!-- MIN = 0, MAX = 8, DEFAULT = 2 -->
            <add key="MatchFinder" value="BT4"/>              <!-- BT2, BT3, BT4, HC4, DEFAULT = BT4 -->
            <add key="NumThreads" value="-1"/>                <!-- AUTO = -1 -->

             */

            int CompressionMode = 1;
            int FastBytes = 128;
            int LiteralContextBits = 3;
            int LiteralPosBits = 0;
            int NumPosBits = 2;
            string MatchFinder = "BT4";


            // le impostazioni non vengono lette da file di configurazione, si utilizzano i valori di default
            //try
            //{
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["CompressionMode"], out CompressionMode);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["DictionarySize"], out DictionarySize);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["FastBytes"], out FastBytes);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["NumCyles"], out NumCyles);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["LiteralContextBits"], out LiteralContextBits);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["LiteralPosBits"], out LiteralPosBits);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["NumPosBits"], out NumPosBits);
            //    Int16.TryParse(System.Configuration.ConfigurationManager.AppSettings["NumThreads"], out NumThreads);
            //    MatchFinder = System.Configuration.ConfigurationManager.AppSettings["MatchFinder"];
            //}
            //catch { }

            //FileStream oInputStream = null;
            //FileStream oOutputStream = null;


            Message = "";
            CoderPropID[] propIDs =
            {
                CoderPropID.DictionarySize,
                CoderPropID.PosStateBits,
                CoderPropID.LitContextBits,
                CoderPropID.LitPosBits,
                CoderPropID.Algorithm,
                CoderPropID.NumFastBytes,
                CoderPropID.MatchFinder,
                CoderPropID.EndMarker
            };
            object[] properties =
            {
                1<<DictionarySize,
                NumPosBits,
                LiteralContextBits,
                LiteralPosBits,
                CompressionMode,
                FastBytes,
                MatchFinder,
                false
            };

            try
            {

                oInputStream.Position = 0;

                //oInputStream = File.OpenRead(InputFile);
                //oOutputStream = File.OpenWrite(OutputFile);

                SevenZip.Compression.LZMA.Encoder encoder = new SevenZip.Compression.LZMA.Encoder();
                encoder.SetCoderProperties(propIDs, properties);
                encoder.WriteCoderProperties(oOutputStream);
                Int64 fileSize = oInputStream.Length;
                for (int i = 0; i < 8; i++)
                    oOutputStream.WriteByte((Byte)(fileSize >> (8 * i)));
#if (DEBUG)
                DateTime inizio = DateTime.Now;
#endif
                encoder.Code(oInputStream, oOutputStream, -1, -1, null);

#if (DEBUG)
                /*Logger.Log(Logger.eLog.INFO, String.Format("Compressione completata: \n" +
                                "     DATI        --> {1} \n" +
                                "     COMPRESSI   --> {0} \n" +
                                "     delta       --> {2} %",
                        Output.Length.ToString("N"),
                        Input.Length.ToString("N"),
                        (Output.Length * 100 / Input.Length).ToString()
                    ));*/
                DateTime fine = DateTime.Now;
                TimeSpan diff = fine.Subtract(inizio);
                //Logger.Log(Logger.eLog.INFO, String.Format("Tempo trascorso:  {0} minuti, {1} secondi", diff.Minutes, diff.Seconds));

#endif
                return true;
            }
            catch (Exception e)
            {
                Message = "Si è verificato un errore durante la compressione LZMA: " + e.Message;
                return false;
            }
        }

        public static byte[] Decode(byte[] data,out string Message)
        {
            using (var input = new MemoryStream(data))
            using (var output = new MemoryStream())
            {
                if (Decode(input, output, out Message))
                {
                    return output.ToArray();
                }
                else
                {
                    return null;
                }
            }
        }

        public static bool Decode(MemoryStream oInputStream, MemoryStream oOutputStream, out string Message)
        {

            try
            {

                Message = "";
                //oInputStream = File.OpenRead(FileInput);
                //oOutputStream = File.OpenWrite(FileOutput);

                byte[] properties = new byte[5];
                if (oInputStream.Read(properties, 0, 5) != 5)
                {
                    Message = "Si è verificato un errore durante la decompressione LZMA: input .lzma is too short";
                    return false;
                }
                SevenZip.Compression.LZMA.Decoder decoder = new SevenZip.Compression.LZMA.Decoder();
                decoder.SetDecoderProperties(properties);

                long outSize = 0;
                for (int i = 0; i < 8; i++)
                {
                    int v = oInputStream.ReadByte();
                    if (v < 0)
                    {
                        Message = "Si è verificato un errore durante la decompressione LZMA: Can't Read 1";
                        return false;
                    }
                    outSize |= ((long)(byte)v) << (8 * i);
                }
                long compressedSize = oInputStream.Length - oInputStream.Position;
                decoder.Code(oInputStream, oOutputStream, compressedSize, outSize, null);
                return true;
            }
            catch (Exception e)
            {
                Message = "Si è verificato un errore durante la decompressione LZMA: " + e.Message;
                return false;
            }
        }

        public static long DimDizionario(string sLZMAFile, out long lDimNoCompresso)
        {

            FileStream oInputStream = null;

            try
            {


                oInputStream = File.OpenRead(sLZMAFile);

                byte[] properties = new byte[5];
                if (oInputStream.Read(properties, 0, 5) != 5)
                {
                    throw new Exception("Si è verificato un errore durante la decompressione LZMA: input .lzma is too short");

                }

                UInt32 dictionarySize = 0;
                for (int i = 0; i < 4; i++)
                    dictionarySize += ((UInt32)(properties[1 + i])) << (i * 8);


                // dimensione file decompresso
                long outSize = 0;
                for (int i = 0; i < 8; i++)
                {
                    int v = oInputStream.ReadByte();
                    if (v < 0)
                        throw new Exception("Si è verificato un errore durante la decompressione LZMA: Can't Read 1");
                    outSize |= ((long)(byte)v) << (8 * i);
                }
                lDimNoCompresso = outSize;

                return dictionarySize;


            }
            catch (Exception e)
            {
                throw new Exception("Si è verificato un errore durante la lettura informazioni LZMA: " + e.Message);

            }
            finally
            {
                if (oInputStream != null)
                {
                    oInputStream.Close();
                    oInputStream = null;
                }
            }
        }
    }
}
