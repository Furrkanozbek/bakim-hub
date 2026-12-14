using MudBlazor;

namespace BakimHub.Web.Components.Layout;

/// <summary>
/// Prometeon marka teması (Prometeon-Frontend-Agents-Skills → brandbook-prometeon).
/// Açık: beyaz baskın zemin, #212B59 yalnızca vurgu, gri #F4F4F6 yan menü; marka paletinde sarı / turuncu yoktur:
/// uyarı ve "devam eden" #5790D3, olumlu #3DB28C, olumsuz #E94B5B. Köşeler düz (2px).
/// Koyu [türetilmiş]: marka koyu zemin tanımlamaz; lacivert tabanlı nötr zemin, vurgu açık mavi.
/// Yazı tipi REM: wwwroot/fonts (CDN yok), app.css ile tüm bileşenlere uygulanır.
/// </summary>
public static class HubTheme
{
    public const string BrandNavy = "#212B59";

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = BrandNavy,
            PrimaryContrastText = "#FFFFFF",
            Secondary = "#5790D3",
            Tertiary = "#27788A",
            Info = "#5790D3",
            Success = "#3DB28C",
            Warning = "#5790D3",
            Error = "#E94B5B",
            Dark = "#1A1A1A",
            Background = "#FFFFFF",
            BackgroundGray = "#F4F4F6",
            Surface = "#FFFFFF",
            AppbarBackground = "#FFFFFF",
            AppbarText = BrandNavy,
            DrawerBackground = "#F4F4F6",
            DrawerText = "#1A1A1A",
            DrawerIcon = "#4D557A",
            TextPrimary = "#1A1A1A",
            TextSecondary = "#666666",
            TextDisabled = "#999999",
            ActionDefault = "#4D557A",
            LinesDefault = "#E9EAEE",
            LinesInputs = "#BCBFCD",
            TableLines = "#E9EAEE",
            TableStriped = "#F4F4F6",
            TableHover = "#E9EAEE",
            Divider = "#E9EAEE"
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#B5D4F4",
            PrimaryContrastText = "#0F1226",
            Secondary = "#5790D3",
            Tertiary = "#59BAB7",
            Info = "#5790D3",
            Success = "#3DB28C",
            Warning = "#5790D3",
            Error = "#E94B5B",
            Background = "#0F1226",
            BackgroundGray = "#12152E",
            Surface = "#151936",
            AppbarBackground = "#151936",
            AppbarText = "#E9EAEE",
            DrawerBackground = "#12152E",
            DrawerText = "#D3D5DE",
            DrawerIcon = "#A6AABD",
            TextPrimary = "#E9EAEE",
            TextSecondary = "#BCBFCD",
            TextDisabled = "#7A809B",
            ActionDefault = "#BCBFCD",
            LinesDefault = "#262B4D",
            LinesInputs = "#343A63",
            TableLines = "#262B4D",
            TableStriped = "#12152E",
            TableHover = "#1D2246",
            Divider = "#262B4D"
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "2px",
            AppbarHeight = "60px",
            DrawerWidthLeft = "264px"
        }
    };
}
