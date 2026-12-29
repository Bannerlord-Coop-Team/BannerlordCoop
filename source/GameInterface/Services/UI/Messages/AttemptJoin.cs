using Coop.Api.Messaging;

namespace GameInterface.Services.UI.Messages;

/// <summary>Joins the server at an IP address, or at a host name the client resolves itself.</summary>
public record AttemptJoin : ICommand
{
    public AttemptJoin(string address, int port, bool enableSteamInvites = false)
        : this(address, port, null, enableSteamInvites)
    {
    }

    public AttemptJoin(string address, int port, string password,
        bool enableSteamInvites = false)
    {
        Address = address;
        Port = port;
        Password = password;
        EnableSteamInvites = enableSteamInvites;
    }

    public string Address { get; }
    public int Port { get; }
    public string Password { get; }
    public bool EnableSteamInvites { get; }
}
