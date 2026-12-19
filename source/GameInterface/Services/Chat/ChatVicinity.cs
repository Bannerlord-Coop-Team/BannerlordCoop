using Common.Voice;
using GameInterface.Configuration;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.Chat;

public interface IChatVicinity
{
    bool HasMapParty(Player player);
    bool AreNear(Player sender, Player listener);
}

/// <summary>Determines whether players have campaign parties within the configured map range.</summary>
public sealed class ChatVicinity : IChatVicinity
{
    private readonly IObjectManager objectManager;
    private readonly float vicinityRange;

    public ChatVicinity(IObjectManager objectManager, IModConfig config)
    {
        this.objectManager = objectManager;
        // Vicinity text deliberately reaches as far as the host's map voice range.
        vicinityRange = config.Data.Voice?.ToRanges().MapMaximum ?? new VoiceRanges().MapMaximum;
    }

    public bool HasMapParty(Player player)
    {
        return objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out _);
    }

    public bool AreNear(Player sender, Player listener)
    {
        if (!objectManager.TryGetObjectWithLogging<MobileParty>(sender.MobilePartyId, out var senderParty)) return false;
        if (!objectManager.TryGetObjectWithLogging<MobileParty>(listener.MobilePartyId, out var listenerParty)) return false;
        return senderParty.GetPosition2D.DistanceSquared(listenerParty.GetPosition2D) <= vicinityRange * vicinityRange;
    }
}
