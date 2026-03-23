using System;
using System.IO;
using System.ServiceProcess;
using System.Text;

namespace WorkstationMonitor
{
    public static class Logger
    {
        private static readonly string LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WorkstationMonitor", "logs");

        static Logger()
        {
            Directory.CreateDirectory(LogDir);
        }

        public static void Log(string message)
        {
            try
            {
                string file = Path.Combine(LogDir, $"log_{DateTime.Now:yyyy-MM-dd}.txt");
                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {message}";
                Console.WriteLine(line);
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    internal static class Program
    {
        static void Main(string[] args)
        {
            // Mode console pour tests : WorkstationMonitor.exe --console
            if (args.Length > 0 && args[0] == "--console")
            {
                Console.OutputEncoding = Encoding.UTF8;
                var svc = new WorkstationMonitorService();
                svc.RunConsole();
                return;
            }

            // Mode service Windows
            ServiceBase.Run(new WorkstationMonitorService());
        }
    }
}
