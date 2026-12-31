using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using System;
using System.Security.Cryptography;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace GameInterface.Services.Weather.Commands;

/// <summary>Debug commands that read or set the weather cache and export the scene samples that feed it.</summary>
internal class WeatherCommands
{
    /// <summary>Reports the event under a party and a digest of the entire cache.</summary>
    public sealed class ReadWeatherCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IWeatherGrid grid;

        public ReadWeatherCommand(ICommandObjectResolver resolver, IWeatherGrid grid)
        {
            this.resolver = resolver;
            this.grid = grid;
        }

        public string Prefix => "coop.debug.weather";
        public string Name => "read";
        public string Description => "Read the grid hash and the weather cell at a party.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { new ExpectedArgs("party_id", "Party name or id.") };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
                return new CoopCommandResult(false, error, "command_failed");

            var events = grid.Capture();
            int index = grid.GetCellIndex(party.Position.ToVec2());
            using var sha = SHA256.Create();
            var hash = BitConverter.ToString(sha.ComputeHash(events)).Replace("-", "");
            return new CoopCommandResult(true,
                $"Hash={hash} Cell={index} Weather={(WeatherEvent)events[index]} Ticks={CampaignTime.Now.NumTicks}");
        }
    }

    /// <summary>Change one authoritative event without moving the party or advancing time.</summary>
    public sealed class SetWeatherCommand : ICoopCommand
    {
        private readonly IWeatherGrid grid;

        public SetWeatherCommand(IWeatherGrid grid)
        {
            this.grid = grid;
        }

        public string Prefix => "coop.debug.weather";
        public string Name => "set";
        public string Description => "Set a cell on the server. The next vanilla weather pass may overwrite it.";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("cell", "Cell index from coop.debug.weather.read."),
            new ExpectedArgs("weather", "Clear, LightRain, HeavyRain, Snowy or Blizzard."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!int.TryParse(args[0], out int index) || index < 0 || index >= grid.Capture().Length)
                return new CoopCommandResult(false, "Invalid weather cell. Use the index from coop.debug.weather.read.", "command_failed");

            // War Sails adds Storm on read. The default weather model never stores it in the cache.
            if (!Enum.TryParse(args[1], true, out WeatherEvent weather) ||
                !Enum.IsDefined(typeof(WeatherEvent), weather) || weather == WeatherEvent.Storm)
                return new CoopCommandResult(false, "Expected Clear, LightRain, HeavyRain, Snowy or Blizzard.", "command_failed");

            grid.SetCell(index, weather);
            return new CoopCommandResult(true, $"Cell={index} Weather={weather}");
        }
    }

    /// <summary>Export the exact scene inputs for comparison with the dedicated server table.</summary>
    public sealed class ExportWeatherCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.weather";
        public string Name => "export";
        public string Description => "Export base64 snow and rain byte pairs in cache order, x first.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs => Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var scene = Campaign.Current.MapSceneWrapper;
            int dimension = Campaign.Current.DefaultWeatherNodeDimension;
            var size = scene.GetTerrainSize();
            var samples = new byte[2 * dimension * dimension];
            int i = 0;
            for (int y = 0; y < dimension; y++)
            {
                for (int x = 0; x < dimension; x++)
                {
                    var position = new Vec2(((float)x / dimension) * size.X, ((float)y / dimension) * size.Y);
                    samples[i++] = (byte)scene.GetSnowAmountAtPosition(position);
                    samples[i++] = (byte)scene.GetRainAmountAtPosition(position);
                }
            }
            return new CoopCommandResult(true, Convert.ToBase64String(samples));
        }
    }
}
