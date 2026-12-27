using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using System.Xml;

namespace GameInterface.Services.Barters;

public interface IBarterPrefabEditor : IGameAbstraction
{
    void AddSpousePortrait(XmlNode root);

    // Adds the ship thumbnail a player trade ship item shows in place of its image.
    void AddShipThumbnail(XmlNode root);

    // Stops a category header's hover and click states from resetting its expand arrow to collapsed.
    void KeepCollapseIndicatorState(XmlNode headerToggle);

    // Adds the Troops toggle and list above Prisoners on a side panel of the barter screen, and leaves any other list panel as it is.
    void AddTroopColumn(XmlNode listPanel);

    // Adds the Ships toggle and list above Misc to a side panel of the barter screen, and leaves any other list panel as it is.
    void AddShipColumn(XmlNode listPanel);
}

public class BarterPrefabEditor : IBarterPrefabEditor
{
    private const string TroopListIdSuffix = "PanelTroopsList";
    private const string ShipListIdSuffix = "PanelShipsList";

    // Vanilla's barter screen spaces each column's gamepad indexes this far apart.
    public const int ColumnIndexStep = 1000;

    public void AddSpousePortrait(XmlNode root)
    {
        var portrait = root.SelectSingleNode("./Children/ImageIdentifierWidget[@Id='ImageIdentifierWidget']");
        if (portrait == null) return;

        var portraits = root.OwnerDocument.CreateElement("Widget");
        portraits.SetAttribute("Id", "Portraits");
        portraits.SetAttribute("WidthSizePolicy", "StretchToParent");
        portraits.SetAttribute("HeightSizePolicy", "StretchToParent");
        portraits.SetAttribute("ClipContents", "true");
        portraits.SetAttribute("DoNotAcceptEvents", "true");
        portraits.InnerXml = "<Children>" +
            "<Widget Id='HeroPortrait' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' " +
                "DoNotAcceptEvents='true' PositionXOffset='@PortraitXOffset'>" +
                "<Children>" + portrait.OuterXml + "</Children>" +
            "</Widget>" +
            "<Widget Id='SpousePortrait' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' " +
                "DoNotAcceptEvents='true' IsVisible='@HasSpouseVisualIdentifier' PositionXOffset='@SpousePortraitXOffset'>" +
                "<Children>" +
                    "<ImageIdentifierWidget DataSource='{SpouseVisualIdentifier}' DoNotAcceptEvents='true' " +
                        "WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' VerticalAlignment='Center' " +
                        "AdditionalArgs='@AdditionalArgs' ImageId='@Id' TextureProviderName='@TextureProviderName' IsBig='true' />" +
                "</Children>" +
            "</Widget>" +
            "</Children>";

        root.SelectSingleNode("./Children").ReplaceChild(portraits, portrait);
        ((XmlElement)root).SetAttribute("ImageIdentifierWidget", "Portraits\\HeroPortrait\\ImageIdentifierWidget");
    }

    public void AddShipThumbnail(XmlNode root)
    {
        var children = root.SelectSingleNode("./Children");
        if (children == null || children.SelectSingleNode("./ShipThumbnailWidget[@Id='ShipThumbnail']") != null) return;

        // Fits the 16:9 thumbnail to the item width, the way War Sails' port list shows it.
        var thumbnail = root.OwnerDocument.CreateElement("ShipThumbnailWidget");
        thumbnail.SetAttribute("Id", "ShipThumbnail");
        thumbnail.SetAttribute("IsVisible", $"@{nameof(PlayerPartyShipBarterItemVM.IsShip)}");
        thumbnail.SetAttribute("DoNotAcceptEvents", "true");
        thumbnail.SetAttribute("WidthSizePolicy", "StretchToParent");
        thumbnail.SetAttribute("HeightSizePolicy", "CoverChildren");
        thumbnail.SetAttribute("VerticalAlignment", "Center");
        thumbnail.SetAttribute("SpriteBrush", "Naval.ShipThumbnails");
        thumbnail.SetAttribute("PrefabId", $"@{nameof(PlayerPartyShipBarterItemVM.ShipPrefabId)}");
        children.AppendChild(thumbnail);
    }

    public void KeepCollapseIndicatorState(XmlNode headerToggle)
    {
        var indicator = headerToggle.SelectSingleNode("./Children/ListPanel[@Id='Description']/Children/BrushWidget[@Id='CollapseIndicator']");
        if (indicator == null) return;

        // Only an ImageWidget can opt out of the states its parent passes down.
        var imageWidget = headerToggle.OwnerDocument.CreateElement("ImageWidget");
        foreach (XmlAttribute attribute in indicator.Attributes)
            imageWidget.SetAttribute(attribute.Name, attribute.Value);
        imageWidget.SetAttribute("OverrideDefaultStateSwitchingEnabled", "true");
        indicator.ParentNode.ReplaceChild(imageWidget, indicator);
    }

    public void AddTroopColumn(XmlNode listPanel)
        => AddColumn(
            listPanel,
            TroopListIdSuffix,
            nextListIdSuffix: "PanelPrisonersList",
            nameof(PlayerPartyBarterVM.TroopLbl),
            (nameof(PlayerPartyBarterVM.LeftTroopList), nameof(PlayerPartyBarterVM.ExecuteTransferAllLeftTroop)),
            (nameof(PlayerPartyBarterVM.RightTroopList), nameof(PlayerPartyBarterVM.ExecuteTransferAllRightTroop)));

    // Others is the Misc column, which stays at the bottom.
    public void AddShipColumn(XmlNode listPanel)
        => AddColumn(
            listPanel,
            ShipListIdSuffix,
            nextListIdSuffix: "PanelOthersList",
            nameof(PlayerPartyBarterVM.ShipLbl),
            (nameof(PlayerPartyBarterVM.LeftShipList), nameof(PlayerPartyBarterVM.ExecuteTransferAllLeftShip)),
            (nameof(PlayerPartyBarterVM.RightShipList), nameof(PlayerPartyBarterVM.ExecuteTransferAllRightShip)));

    // Puts the new column above the next one, or last when the panel has no such column.
    private static void AddColumn(
        XmlNode listPanel,
        string listIdSuffix,
        string nextListIdSuffix,
        string label,
        (string List, string TransferAll) left,
        (string List, string TransferAll) right)
    {
        var panelId = listPanel.Attributes?["Id"]?.Value;
        var isRightSide = panelId == "RightPanelListPanel";
        if (!isRightSide && panelId != "LeftPanelListPanel") return;

        var children = listPanel.SelectSingleNode("./Children");
        var side = isRightSide ? "Right" : "Left";
        var listId = side + listIdSuffix;
        if (children == null || children.SelectSingleNode($"./NavigatableListPanel[@Id='{listId}']") != null) return;

        var (dataSource, transferAll) = isRightSide ? right : left;
        var fragment = listPanel.OwnerDocument.CreateDocumentFragment();
        fragment.InnerXml =
            $"<BarterToggleTuple ListPanel='..\\{listId}' Parameter.ToggleTitleLbl='@{label}' Parameter.ToggleValueLbl='' " +
                $"Parameter.TransferAllAction='{transferAll}' WidgetToClose='..\\{listId}' RenderLate='true' />" +
            $"<NavigatableListPanel Id='{listId}' DataSource='{{{dataSource}}}' WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' " +
                "StackLayout.LayoutMethod='VerticalTopToBottom' MarginTop='2'>" +
                "<ItemTemplate><BarterItemTuple /></ItemTemplate>" +
            "</NavigatableListPanel>";
        var toggle = (XmlElement)fragment.FirstChild;
        var list = (XmlElement)fragment.LastChild;
        if (isRightSide)
        {
            toggle.SetAttribute("Parameter.IsRightSideItem", "true");
            ((XmlElement)list.SelectSingleNode("./ItemTemplate/BarterItemTuple")).SetAttribute("Parameter.IsRightSideItem", "true");
            list.SetAttribute("MarginLeft", "3");
        }

        var nextToggle = children.SelectSingleNode($"./BarterToggleTuple[@ListPanel='..\\{side}{nextListIdSuffix}']") as XmlElement;
        if (int.TryParse(nextToggle?.GetAttribute("GamepadNavigationIndex"), out var nextIndex))
        {
            // The new column takes the next one's gamepad indexes and every column below moves on, so gamepad order follows the column order.
            MoveColumnIndexes(children, nextToggle);
            SetColumnIndexes(toggle, list, nextIndex);
        }
        children.InsertBefore(fragment, nextToggle);
    }

    // Moves the gamepad indexes of a column and every column below it one column on.
    private static void MoveColumnIndexes(XmlNode children, XmlElement firstToggle)
    {
        for (XmlNode node = firstToggle; node != null; node = node.NextSibling)
        {
            if (node is not XmlElement { Name: "BarterToggleTuple" } toggle) continue;
            if (!int.TryParse(toggle.GetAttribute("GamepadNavigationIndex"), out var index)) continue;

            var listId = toggle.GetAttribute("ListPanel").Replace("..\\", string.Empty);
            if (children.SelectSingleNode($"./NavigatableListPanel[@Id='{listId}']") is not XmlElement list) continue;

            SetColumnIndexes(toggle, list, index + ColumnIndexStep);
        }
    }

    // Like vanilla's other columns, the list's items take every index after its toggle up to the next column's toggle.
    private static void SetColumnIndexes(XmlElement toggle, XmlElement list, int toggleIndex)
    {
        toggle.SetAttribute("GamepadNavigationIndex", toggleIndex.ToString());
        list.SetAttribute("MinIndex", (toggleIndex + 1).ToString());
        list.SetAttribute("MaxIndex", (toggleIndex + ColumnIndexStep - 1).ToString());
    }
}
