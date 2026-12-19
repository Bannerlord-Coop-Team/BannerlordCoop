using Common.Util;
using Coop.Api;
using GameInterface.Policies;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopPatchPolicy"/>
internal class CoopPatchPolicy : ICoopPatchPolicy
{
    public bool IsOriginalAllowed() => CallOriginalPolicy.IsOriginalAllowed();

    public IDisposable AllowOriginals() => new AllowedThread();
}
