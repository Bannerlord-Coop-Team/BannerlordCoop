using Common.Logging;
using Serilog;
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TaleWorlds.Localization;

namespace Coop.Core.Client.Services.Session;

/// <summary>Finds where a rented server runs right now, waking it if it sleeps.</summary>
public interface IRentedServerLocator
{
    /// <summary>Never fails because of the service: no answer from it is <see cref="RentedServerLocation.Unknown"/>.</summary>
    Task<RentedServerLocation> LocateAsync(Guid serverGuid, CancellationToken cancellationToken);
}

/// <summary>Asks the server rental API for a server's address, which also starts its wake.</summary>
public class RentedServerLocator : IRentedServerLocator, IDisposable
{
    /// <summary>Points the game at another rental API, such as a local one for tests.</summary>
    public const string ApiUrlVariable = "COOP_RENTED_SERVER_API_URL";

    // TODO: fill in the public address, such as https://host without a trailing slash. While empty, no request is made.
    private const string PublicApiUrl = "";

    private static readonly ILogger Logger = LogManager.GetLogger<RentedServerLocator>();
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient httpClient;
    private readonly string apiUrl;

    public RentedServerLocator() : this(
        new HttpClient { Timeout = RequestTimeout },
        Environment.GetEnvironmentVariable(ApiUrlVariable) ?? PublicApiUrl)
    {
    }

    internal RentedServerLocator(HttpClient httpClient, string apiUrl)
    {
        this.httpClient = httpClient;
        this.apiUrl = apiUrl;
    }

    public void Dispose() => httpClient.Dispose();

    public async Task<RentedServerLocation> LocateAsync(Guid serverGuid, CancellationToken cancellationToken)
    {
        if (apiUrl.Length == 0) return RentedServerLocation.Unknown;

        try
        {
            using var response = await httpClient
                .PostAsync($"{apiUrl}/v2/servers/{serverGuid}/connect", null, cancellationToken)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Logger.Information("The rental API answered {StatusCode} for server {ServerGuid}", (int)response.StatusCode, serverGuid);

            var answer = JsonSerializer.Deserialize<ConnectAnswer>(body);
            if (!response.IsSuccessStatusCode) return new RentedServerLocation(null, GetRefusalText(answer.ErrorCode));

            return new RentedServerLocation(new IPEndPoint(IPAddress.Parse(answer.Host), answer.ExternalPort), null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.Warning(ex, "The rental API gave no usable answer for server {ServerGuid}", serverGuid);
            return RentedServerLocation.Unknown;
        }
    }

    // Null for an unknown server and for errors of the service itself, which say nothing about the server.
    private static TextObject GetRefusalText(string errorCode)
    {
        switch (errorCode)
        {
            case "GRACE_SUSPENDED":
                return new TextObject("{=str_coop_connection_rented_suspended}" +
                    "This server is suspended because its owner's membership has ended. It can be joined again once the membership is renewed.");
            case "NO_CAPACITY":
                return new TextObject("{=str_coop_connection_rented_no_capacity}" +
                    "There is no free place to start this server right now. Try again in a few minutes.");
            case "NO_RESTORE_POINT":
                return new TextObject("{=str_coop_connection_rented_no_restore_point}" +
                    "This server cannot start because it has no backup to restore. Its owner should contact support.");
            case "RATE_LIMITED":
                return new TextObject("{=str_coop_connection_rented_rate_limited}" +
                    "Too many join attempts. Wait a minute, then try again.");
            default:
                return null;
        }
    }

    /// <summary>JSON body of the connect route: the address on success, the error code on a refusal.</summary>
    private sealed class ConnectAnswer
    {
        [JsonPropertyName("host")]
        public string Host { get; set; }

        [JsonPropertyName("external_port")]
        public int ExternalPort { get; set; }

        [JsonPropertyName("error_code")]
        public string ErrorCode { get; set; }
    }
}

/// <summary>Where to dial a rented server, or why it can't be joined. Neither is set when the service doesn't know it.</summary>
public sealed class RentedServerLocation
{
    public static readonly RentedServerLocation Unknown = new RentedServerLocation(null, null);

    public IPEndPoint Endpoint { get; }
    public TextObject Refusal { get; }

    public RentedServerLocation(IPEndPoint endpoint, TextObject refusal)
    {
        Endpoint = endpoint;
        Refusal = refusal;
    }
}
