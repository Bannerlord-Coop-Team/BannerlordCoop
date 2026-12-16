using System;
using System.IO;
using System.Xml;
using TaleWorlds.Core;

namespace GameInterface.Tests.Services.AdvancedStart;

/// <summary>Loads the mod's shipped strings into <see cref="GameTexts"/> for popups, labels and lock reasons, and puts the
/// previous ones back on dispose.</summary>
internal sealed class ShippedGameTexts : IDisposable
{
    private readonly GameTextManager previousTexts = GameTexts._gameTextManager;

    public ShippedGameTexts()
    {
        var strings = new XmlDocument();
        strings.Load(Path.Combine(AppContext.BaseDirectory, "global_strings.xml"));
        GameTexts._gameTextManager = new GameTextManager();
        GameTexts._gameTextManager.LoadFromXML(strings);
    }

    public void Dispose()
    {
        GameTexts._gameTextManager = previousTexts;
    }
}
