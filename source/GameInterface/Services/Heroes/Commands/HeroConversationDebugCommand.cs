#if DEBUG
using Coop.Api.Commands;
using Common;
using GameInterface.CoopSessionData;
using GameInterface.Services.Entity;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Conversation;
using GameInterface.Utils.Commands;
using System.Collections.Generic;
using System.Globalization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Heroes.Commands;

internal class HeroConversationDebugCommand
{

    private static CoopCommandResult Succeeded(string output) =>

        new CoopCommandResult(true, output);


    private static CoopCommandResult Failed(string output) =>

        new CoopCommandResult(false, output, "command_failed");


    public sealed class HeroConversationOpenCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public HeroConversationOpenCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "open";

        public string Description => "Opens a conversation with a registered hero.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("hero_id", "Hero name or id to converse with; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsServer) return Failed("Run coop.debug.hero_conversation.open on a client.");
            if (!resolver.TryResolveHero(args[0], out var hero, out var error)) return Failed(error);
            if (Campaign.Current.ConversationManager.IsConversationInProgress)
                return Failed("A conversation is already active.");
            if (PlayerEncounter.Current != null && !IsVisitingHerosSettlement(hero))
            {
                return Failed("A player encounter is already active.");
            }

            Campaign.Current.CurrentConversationContext = ConversationContext.Default;
            CampaignMapConversation.OpenConversation(
                new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty, noHorse: true),
                new ConversationCharacterData(
                    hero.CharacterObject,
                    hero.PartyBelongedTo?.Party,
                    noHorse: true));

            return Succeeded(GetState(hero));

        }

        // A town menu talk, not a siege or battle that happens to be at the hero's settlement
        private static bool IsVisitingHerosSettlement(Hero hero)
        {
            var settlement = hero.CurrentSettlement;
            return settlement != null && PlayerEncounter.EncounterSettlement == settlement &&
                PlayerEncounter.Battle == null && !settlement.IsUnderSiege;
        }
    }

    public sealed class HeroConversationChooseCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "choose";

        public string Description => "Lists the current line and options, or picks an option by index, or continues with 'continue'.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("option", "An option index or 'continue'. Omit to list.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var manager = Campaign.Current.ConversationManager;
            if (!manager.IsConversationInProgress) return Failed("No conversation is active.");

            var conversationHero = Hero.OneToOneConversationHero;
            if (conversationHero?.Issue != null &&
                ContainerProvider.TryResolve<IObjectManager>(out var objectManager) &&
                objectManager.TryGetId(conversationHero, out var issueOwnerId) &&
                ContainerProvider.TryResolve<IIssueConversationTracker>(out var tracker) &&
                ContainerProvider.TryResolve<IControllerIdProvider>(out var controller) &&
                !tracker.TryGet(issueOwnerId, controller.ControllerId, conversationHero.Issue.StringId))
            {
                return Failed($"Server has not approved issue conversation for {issueOwnerId ?? conversationHero.StringId} ({conversationHero.Issue.StringId}).");
            }

            if (args.Count > 0)
            {
                if (args[0] == "continue")
                {
                    // Vanilla ignores a continue while the player has a choice to make
                    if (manager.CurOptions.Count > 1)
                    {
                        return Failed($"Pick one of the {manager.CurOptions.Count} options instead.");
                    }

                    manager.ContinueConversation();
                }
                else if (int.TryParse(args[0], out var index) && index >= 0 && index < manager.CurOptions.Count)
                {
                    if (!manager.CurOptions[index].IsClickable)
                    {
                        return Failed($"Option {index} is disabled.");
                    }

                    manager.DoOption(index);
                }
                else
                {
                    return Failed($"Unknown option '{args[0]}'.");
                }
            }

            if (!manager.IsConversationInProgress) return Succeeded("CONVERSATION_ENDED");

            var output = new System.Text.StringBuilder();
            output.AppendLine($"LINE: {manager.CurrentSentenceText}");
            for (var i = 0; i < manager.CurOptions.Count; i++)
            {
                var option = manager.CurOptions[i];
                output.AppendLine($"{i}: [{option.Id}] {option.Text}{(option.IsClickable ? "" : " (disabled)")}");
            }

            return Succeeded(output.ToString());
        }
    }

    public sealed class HeroConversationStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public HeroConversationStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "state";

        public string Description => "Reports the current hero conversation state.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("hero_id", "Optional hero name or id to compare with the active conversation; quote names with spaces.", false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsServer) return Failed("Run coop.debug.hero_conversation.state on a client.");

            Hero hero;
            if (args.Count == 1)
            {
                if (!resolver.TryResolveHero(args[0], out hero, out var error)) return Failed(error);
            }
            else
            {
                hero = Hero.OneToOneConversationHero;
                if (hero == null) return Succeeded("CONVERSATION_STATE active=false heroId=none");
            }

            return Succeeded(GetState(hero));

        }
    }

    public sealed class HeroConversationCloseCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "close";

        public string Description => "Closes the active hero conversation.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsServer) return Failed("Run coop.debug.hero_conversation.close on a client.");

            if (Campaign.Current.ConversationManager.IsConversationInProgress)
                Campaign.Current.ConversationManager.EndConversation();
            Campaign.Current.PlayerEncounter = null;

            return Succeeded("CONVERSATION_CLOSED");

        }
    }

    public sealed class HeroConversationSetHasMetCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IObjectManager objectManager;

        public HeroConversationSetHasMetCoopCommand(ICommandObjectResolver resolver, IObjectManager objectManager)
        {
            this.resolver = resolver;
            this.objectManager = objectManager;
        }

        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "set_has_met";

        public string Description => "Sets whether the local player has met a hero.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("hero_id", "Hero name or id; quote names with spaces."),
            new ExpectedArgs("has_met", "True when the hero should be marked as met."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!bool.TryParse(args[1], out var hasMet))
                return Failed($"Unable to parse {args[1]} as a boolean.");
            if (!resolver.TryResolveHero(args[0], out var hero, out var error)) return Failed(error);
            if (!objectManager.TryGetId(hero, out var heroId))
                return Failed($"Hero '{hero.Name}' is not registered with the object manager.");

            if (hasMet)
                hero.SetHasMet();
            else
                hero.HasMet = false;

            return Succeeded($"HERO_HAS_MET side={(ModInformation.IsServer ? "server" : "client")} " +
                $"heroId={heroId} hasMet={hero.HasMet}");

        }
    }

    public sealed class HeroConversationMeetingStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IObjectManager objectManager;

        public HeroConversationMeetingStateCoopCommand(ICommandObjectResolver resolver, IObjectManager objectManager)
        {
            this.resolver = resolver;
            this.objectManager = objectManager;
        }

        public string Prefix => "coop.debug.hero_conversation";

        public string Name => "meeting_state";

        public string Description => "Reports cached meeting state for two heroes.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("player_hero_id", "Player hero name or id; quote names with spaces."),
            new ExpectedArgs("met_hero_id", "Met hero name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient) return Failed("Run coop.debug.hero_conversation.meeting_state on the server.");
            if (!ContainerProvider.TryResolve<ICoopSessionProvider>(out var sessionProvider))
                return Failed($"Unable to get {nameof(ICoopSessionProvider)}");

            if (!resolver.TryResolveHero(args[0], out var playerHero, out var error)) return Failed(error);
            if (!resolver.TryResolveHero(args[1], out var metHero, out error)) return Failed(error);
            if (!objectManager.TryGetId(playerHero, out var playerHeroId))
                return Failed($"Hero '{playerHero.Name}' is not registered with the object manager.");
            if (!objectManager.TryGetId(metHero, out var metHeroId))
                return Failed($"Hero '{metHero.Name}' is not registered with the object manager.");

            long lastMeetingTicks = 0;
            var playerLastMeetingTimes = sessionProvider.CoopSession?.HeroMeetingData?.PlayerLastMeetingTimes;
            bool hasEntry = playerLastMeetingTimes != null &&
                playerLastMeetingTimes.TryGetValue(playerHeroId, out var meetingTimes) &&
                meetingTimes != null &&
                meetingTimes.TryGetValue(metHeroId, out lastMeetingTicks);

            return Succeeded($"HERO_MEETING_DATA playerHeroId={playerHeroId} metHeroId={metHeroId} " +
                $"hasEntry={hasEntry} lastMeetingTicks={(hasEntry ? lastMeetingTicks.ToString(CultureInfo.InvariantCulture) : "none")}");

        }
    }

    private static string GetState(Hero hero)
    {
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            return $"Unable to get {nameof(IObjectManager)}";
        string heroId = objectManager.TryGetId(hero, out var id) ? id : "unregistered";
        bool active = Campaign.Current.ConversationManager.IsConversationInProgress;
        bool selected = Hero.OneToOneConversationHero == hero;
        bool first = active && selected && Campaign.Current.ConversationManager.CurrentConversationIsFirst;
        int relation = Hero.MainHero.GetRelation(hero);

        return $"CONVERSATION_STATE active={active} selected={selected} heroId={heroId} " +
            $"heroName='{hero.Name}' first={first} hasMet={hero.HasMet} relation={relation}";
    }
}
#endif
