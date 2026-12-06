namespace FrnRA.Common
{
    public enum FrnClientKind
    {
        AlterFrn = 0,
        FrnNet = 1
    }

    public static class FrnClientFiles
    {
        public const string AlterConfig = "alterfrn.config";
        public const string LegacyAlterConfig = "frnconsole.cfg.unix";
        public const string NetConfig = "frnnet.yaml";
        public const string AlterExecutable = "FRNClientConsole";
        public const string NetExecutable = "Frn.Console";

        public static bool IsAlterConfig(string name) =>
            string.Equals(name, AlterConfig, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, LegacyAlterConfig, StringComparison.OrdinalIgnoreCase);

        public static bool IsNetConfig(string name) =>
            string.Equals(name, NetConfig, StringComparison.OrdinalIgnoreCase);
    }
}