using GameInterface.Services.Barters;
using System;
using System.IO;
using System.Linq;
using System.Xml;
using Xunit;

namespace GameInterface.Tests.Services.Barters;

public class BarterPrefabEditorTests
{
    [Theory]
    [InlineData("Left")]
    [InlineData("Right")]
    public void AddTroopAndShipColumns_InstalledPrefab_KeepsGamepadIndexesInColumnOrder(string side)
    {
        var document = new XmlDocument();
        document.Load(Path.Combine(AppContext.BaseDirectory, "BarterScreen.xml"));
        var panel = document.SelectSingleNode($"//ListPanel[@Id='{side}PanelListPanel']")!;
        var editor = new BarterPrefabEditor();

        editor.AddTroopColumn(panel);
        editor.AddShipColumn(panel);

        var children = panel.SelectSingleNode("./Children")!.ChildNodes.OfType<XmlElement>().ToList();
        var toggles = children.Where(child => child.Name == "BarterToggleTuple").ToList();
        var listIds = new[] { "Fiefs", "Troops", "Prisoners", "Items", "Diplomatic", "Ships", "Others" }
            .Select(column => $"{side}Panel{column}List")
            .ToList();
        Assert.Equal(listIds.Select(listId => $"..\\{listId}"), toggles.Select(toggle => toggle.GetAttribute("ListPanel")));

        var firstIndex = int.Parse(toggles[0].GetAttribute("GamepadNavigationIndex"));
        // Fiefs is above both new columns, so it keeps vanilla's indexes.
        for (int i = 1; i < toggles.Count; i++)
        {
            var list = children[children.IndexOf(toggles[i]) + 1];
            Assert.Equal(listIds[i], list.GetAttribute("Id"));
            AssertColumnIndexes(toggles[i], list, firstIndex + (i * BarterPrefabEditor.ColumnIndexStep));
        }

        var rightSideItem = side == "Right" ? "true" : string.Empty;
        foreach (var newToggle in new[] { toggles[1], toggles[5] })
        {
            var newList = children[children.IndexOf(newToggle) + 1];
            Assert.Equal(rightSideItem, newToggle.GetAttribute("Parameter.IsRightSideItem"));
            Assert.Equal(rightSideItem, ((XmlElement)newList.SelectSingleNode("./ItemTemplate/BarterItemTuple")!).GetAttribute("Parameter.IsRightSideItem"));
        }

        var edited = panel.OuterXml;
        editor.AddTroopColumn(panel);
        editor.AddShipColumn(panel);
        Assert.Equal(edited, panel.OuterXml);
    }

    private static void AssertColumnIndexes(XmlElement toggle, XmlElement list, int toggleIndex)
    {
        Assert.Equal(toggleIndex.ToString(), toggle.GetAttribute("GamepadNavigationIndex"));
        Assert.Equal((toggleIndex + 1).ToString(), list.GetAttribute("MinIndex"));
        Assert.Equal((toggleIndex + BarterPrefabEditor.ColumnIndexStep - 1).ToString(), list.GetAttribute("MaxIndex"));
    }
}
