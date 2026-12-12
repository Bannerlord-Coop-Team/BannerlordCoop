using Common.Messaging;

namespace GameInterface.Services.UI.Messages;

/// <summary>Requests a web link from a co-op menu, including before a session exists.</summary>
internal record OpenLink(string Url) : ICommand;
