using Microsoft.Extensions.Configuration;
using Serilog;

namespace FrnRA.Utils
{
    public class Logger
    {
        public enum eLog : byte
        {
            DEBUG = 5,
            INFO = 4,
            WARNING = 3,
            ERROR = 2,
            FATAL = 1,
            NESSUNO = 0
        }

        static ILogger _log = CreateLogger(typeof(Logger));

        static eLog _logLevel = Logger.eLog.DEBUG;
        static DateTime _ValidityDate = DateTime.Now;

        public static eLog LogLevel
        {
            get { return Logger._logLevel; }
            set { Logger._logLevel = value; }
        }

        /// <summary>
        /// Restituisce un'istanza del Logget di Log4Net
        /// </summary>
        /// <param name="objref">Riferimento all'istanza corrente della classe dove viene implementato il logger</param>
        /// <returns>Logger</returns>
        internal static ILogger CreateLogger(object objref)
        {
            try
            {

                ILogger logger = null;

                if (logger == null)
                {

                    var configuration = new ConfigurationBuilder()
                       .AddJsonFile("appsettings.json")
                       .Build();

                    logger = new LoggerConfiguration()
                       .ReadFrom.Configuration(configuration)
                       .CreateLogger();

                }

                return logger;
            }
            catch (Exception e)
            {
                throw new Exception("Errore durante la crezione del Logger. " + e.Message);
            }
        }

        private static void Log(eLog level, string Message, Exception e, params object[] args)
        {
            if (level <= _logLevel)
                switch (level)
                {
                    case Logger.eLog.DEBUG:
                        if (e != null)
                            _log.Debug(e, Message);
                        else
                            _log.Debug(Message, args);
                        break;

                    case Logger.eLog.INFO:
                        if (e != null)
                            _log.Information(e, Message);
                        else
                            _log.Information(Message, args);
                        break;

                    case Logger.eLog.WARNING:
                        if (e != null)
                            _log.Warning(e, Message);
                        else
                            _log.Warning(Message, args);
                        break;

                    case Logger.eLog.ERROR:
                        if (e != null)
                            _log.Error(e, Message);
                        else
                            _log.Error(Message, args);
                        break;

                    case Logger.eLog.FATAL:
                        if (e != null)
                            _log.Fatal(e, Message);
                        else
                            _log.Fatal(Message, args);
                        break;
                }
        }

        public static void Log(eLog level, string Message)
        {
            Log(level, Message, null, null);
        }

        public static void Log(eLog level, string Message, params object[] args)
        {
            Log(level, Message, null, args);
        }

        public static void Log(eLog level, string Message, Exception e)
        {
            Log(level, Message, e, null);
        }

        public static ILogger GetLog
        {
            get
            {
                return _log;
            }
        }
    }
}
