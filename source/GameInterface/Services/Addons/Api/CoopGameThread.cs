using Common;
using Coop.Api;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopGameThread"/>
internal class CoopGameThread : ICoopGameThread
{
    public void RunSafe(Action action)
    {
        GameThread.RunSafe(action);
    }
}
