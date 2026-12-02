using System.Net;

namespace RulesDesk;

internal sealed record ModelServer(string Id, string Name, int? Port)
{
    public static readonly ModelServer[] Presets =
    [
        new("lm-studio", "LM Studio", 1234),
        new("ollama", "Ollama", 11434),
        new("custom", "Custom local server", null)
    ];

    public static ModelServer Find(string id) => Presets.FirstOrDefault(preset => preset.Id == id)
        ?? throw new ArgumentException("Choose lm-studio, ollama, or custom as the server.");

    public ModelEndpoint Connect(string? endpoint = null, int? portOverride = null)
    {
        if (Port is int port)
        {
            if (endpoint is not null)
                throw new ArgumentException("Choose the custom preset to specify an endpoint URL.");
            return new(new Uri($"http://127.0.0.1:{portOverride ?? port}/v1/"), Id == "lm-studio");
        }

        if (portOverride is not null || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.Port is < 1 or > 65535
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || !uri.IsLoopback)
            throw new ArgumentException("Enter an HTTP or HTTPS loopback API URL, such as http://127.0.0.1:8080/v1/.");

        var address = new UriBuilder(uri);
        if (!IPAddress.TryParse(uri.DnsSafeHost, out var ip))
            address.Host = "127.0.0.1";
        else if (!IPAddress.IsLoopback(ip))
            throw new ArgumentException("Enter a loopback IP address.");
        address.Path = uri.AbsolutePath == "/" ? "/v1/" : uri.AbsolutePath.TrimEnd('/') + "/";
        return new(address.Uri, false);
    }
}

internal sealed record ModelEndpoint(Uri Address, bool UseLmStudioToken);
