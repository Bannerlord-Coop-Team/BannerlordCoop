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
    [InlineData("Left", false)]
    [InlineData("Right", true)]
    public void AddShipColumn_InstalledPrefab_PutsShipsBeforeOthersWithOthersGamepadIndexes(string side, bool isRightSide)
    {
        var document = new XmlDocument();
        document.Load(Path.Combine(AppContext.BaseDirectory, "BarterScreen.xml"));
        var panel = document.SelectSingleNode($"//ListPanel[@Id='{side}PanelListPanel']")!;
        var othersToggle = (XmlElement)panel.SelectSingleNode($"./Children/BarterToggleTuple[@ListPanel='..\\{side}PanelOthersList']")!;
        var othersList = (XmlElement)panel.SelectSingleNode($"./Children/NavigatableListPanel[@Id='{side}PanelOthersList']")!;
        var othersIndex = int.Parse(othersToggle.GetAttribute("GamepadNavigationIndex"));
        var editor = new BarterPrefabEditor();

        editor.AddShipColumn(panel, isRightSide);

        var children = panel.SelectSingleNode("./Children")!.ChildNodes.OfType<XmlElement>().ToList();
        var shipsToggle = children[children.IndexOf(othersToggle) - 2];
        var shipsList = children[children.IndexOf(othersToggle) - 1];
        var listId = side + BarterPrefabEditor.ShipListIdSuffix;
        Assert.Equal($"..\\{listId}", shipsToggle.GetAttribute("ListPanel"));
        Assert.Equal(listId, shipsList.GetAttribute("Id"));
        AssertColumnIndexes(shipsToggle, shipsList, othersIndex);
        AssertColumnIndexes(othersToggle, othersList, othersIndex + BarterPrefabEditor.ColumnIndexStep);

        var rightSideItem = isRightSide ? "true" : string.Empty;
        Assert.Equal(rightSideItem, shipsToggle.GetAttribute("Parameter.IsRightSideItem"));
        Assert.Equal(rightSideItem, ((XmlElement)shipsList.SelectSingleNode("./ItemTemplate/BarterItemTuple")!).GetAttribute("Parameter.IsRightSideItem"));

        var edited = panel.OuterXml;
        editor.AddShipColumn(panel, isRightSide);
        Assert.Equal(edited, panel.OuterXml);
    }

    private static void AssertColumnIndexes(XmlElement toggle, XmlElement list, int toggleIndex)
    {
        Assert.Equal(toggleIndex.ToString(), toggle.GetAttribute("GamepadNavigationIndex"));
        Assert.Equal((toggleIndex + 1).ToString(), list.GetAttribute("MinIndex"));
        Assert.Equal((toggleIndex + BarterPrefabEditor.ColumnIndexStep - 1).ToString(), list.GetAttribute("MaxIndex"));
    }
}
