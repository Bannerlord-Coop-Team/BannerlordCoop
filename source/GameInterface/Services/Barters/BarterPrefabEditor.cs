using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using System.Xml;

namespace GameInterface.Services.Barters;

public interface IBarterPrefabEditor : IGameAbstraction
{
    void AddSpousePortrait(XmlNode root);

    // Adds the ship thumbnail a player trade ship item shows in place of its image.
    void AddShipThumbnail(XmlNode root);

    // Adds the Ships toggle and list to the end of a side panel of the barter screen.
    void AddShipColumn(XmlNode sidePanel, bool isRightSide);
}

public class BarterPrefabEditor : IBarterPrefabEditor
{
    public const string ShipListIdSuffix = "PanelShipsList";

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

    public void AddShipColumn(XmlNode sidePanel, bool isRightSide)
    {
        var children = sidePanel.SelectSingleNode("./Children");
        var side = isRightSide ? "Right" : "Left";
        var listId = side + ShipListIdSuffix;
        if (children == null || children.SelectSingleNode($"./NavigatableListPanel[@Id='{listId}']") != null) return;

        var rightSideAttribute = isRightSide ? "Parameter.IsRightSideItem='true' " : string.Empty;
        var rightSideMargin = isRightSide ? "MarginLeft='3' " : string.Empty;
        var transferAll = isRightSide ? nameof(PlayerPartyBarterVM.ExecuteTransferAllRightShip) : nameof(PlayerPartyBarterVM.ExecuteTransferAllLeftShip);
        var shipList = isRightSide ? nameof(PlayerPartyBarterVM.RightShipList) : nameof(PlayerPartyBarterVM.LeftShipList);

        // Ships take the Others navigation indexes and Others moves after them, so gamepad order follows the column order.
        var fragment = sidePanel.OwnerDocument.CreateDocumentFragment();
        fragment.InnerXml =
            $"<BarterToggleTuple ListPanel='..\\{listId}' {rightSideAttribute}Parameter.ToggleTitleLbl='@{nameof(PlayerPartyBarterVM.ShipLbl)}' Parameter.ToggleValueLbl='' " +
                $"Parameter.TransferAllAction='{transferAll}' WidgetToClose='..\\{listId}' RenderLate='true' GamepadNavigationIndex='5001' />" +
            $"<NavigatableListPanel Id='{listId}' DataSource='{{{shipList}}}' WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' " +
                $"{rightSideMargin}StackLayout.LayoutMethod='VerticalTopToBottom' MarginTop='2' MinIndex='5002' MaxIndex='6000'>" +
                $"<ItemTemplate><BarterItemTuple {rightSideAttribute}/></ItemTemplate>" +
            "</NavigatableListPanel>";

        // Others is the Misc column, which stays at the bottom. Without it the Ships column just goes last.
        var othersToggle = children.SelectSingleNode($"./BarterToggleTuple[@ListPanel='..\\{side}PanelOthersList']") as XmlElement;
        var othersList = children.SelectSingleNode($"./NavigatableListPanel[@Id='{side}PanelOthersList']") as XmlElement;
        othersToggle?.SetAttribute("GamepadNavigationIndex", "6001");
        othersList?.SetAttribute("MinIndex", "6002");
        othersList?.SetAttribute("MaxIndex", "7000");
        children.InsertBefore(fragment, othersToggle);
    }
}
