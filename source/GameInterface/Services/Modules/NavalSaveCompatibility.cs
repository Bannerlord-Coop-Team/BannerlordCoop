using Common;
using GameInterface.Localization;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Localization;

namespace GameInterface.Services.Modules;

/// <summary>
/// Refuses to host a save whose NavalDLC status, fixed when it was created, differs from this process's War Sails decision.
/// </summary>
public interface INavalSaveCompatibility
{
    /// <summary>Null when the save can be hosted, otherwise a reason naming the save and the fix.</summary>
    TextObject GetHostRefusal(string saveName, IEnumerable<string> saveModuleIds);
}

/// <inheritdoc cref="INavalSaveCompatibility"/>
public class NavalSaveCompatibility : INavalSaveCompatibility
{
    /// <inheritdoc/>
    public TextObject GetHostRefusal(string saveName, IEnumerable<string> saveModuleIds)
    {
        bool savedWithNaval = (saveModuleIds ?? Enumerable.Empty<string>()).Contains(ModInformation.NavalDlcModuleId);
        if (savedWithNaval == ModInformation.IsNavalEnabled) return null;

        TextObject text;
        if (ModInformation.IsNavalEnabled)
        {
            text = new TextObject("{=str_coop_modules_save_missing_naval}Save '{SAVE_NAME}' was made without NavalDLC and a campaign can't gain it later. " +
                "Host a save made with NavalDLC, or turn War Sails off.");
        }
        else
        {
            text = new TextObject("{=str_coop_modules_save_has_naval}Save '{SAVE_NAME}' was made with NavalDLC, " +
                "which War Sails off can't load. " +
                "Host a save made without NavalDLC, or turn War Sails on.");
        }
        return text.SetTextVariable("SAVE_NAME", LiteralText.From(saveName));
    }
}
