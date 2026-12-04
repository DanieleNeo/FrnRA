namespace FrnRA.Common
{
    public sealed class MqttOptions
    {
        public const string SectionName = "Mqtt";

        public MqttOptions()
        {
        }

        public MqttOptions(string host, int port, bool use_tls, string username, string password, bool clean_session, int keepalive_seconds)
        {
            Host = host;
            Port = port;
            UseTls = use_tls;
            Username = username;
            Password = password;
            CleanSession = clean_session;
            KeepAliveSeconds = keepalive_seconds;
        }

        public string Host { get; init; } = default!;
        public int Port { get; init; } = 1883;
        public bool UseTls { get; init; }
        public string Username { get; init; }
        public string Password { get; init; }
        public bool CleanSession { get; init; } = true;
        public int KeepAliveSeconds { get; init; } = 30;
    }
}
