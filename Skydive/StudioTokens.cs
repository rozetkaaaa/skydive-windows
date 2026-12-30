using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace DeskDiveTray
{
    internal enum CapsuleState
    {
        Standby,
        Listening,
        Working,
        Retrying,
        Error
    }

    internal enum AnswerCardSeverity
    {
        Normal,
        Warning,
        Error
    }

    internal static class StudioTokens
    {
        private static readonly object BrushCacheLock = new object();
        private static readonly Dictionary<uint, System.Windows.Media.SolidColorBrush> BrushCache =
            new Dictionary<uint, System.Windows.Media.SolidColorBrush>(64);

        // Verified OKLCH Obsidian Dark tokens (WCAG 2.2 AA/AAA: dark IDE separation + >= 14.5:1 primary ink)
        public static readonly System.Windows.Media.Color ObsidianBg = ColorFromHex(0xF8, 0x1A, 0x1D, 0x24);
        public static readonly System.Windows.Media.Color ElevatedBg = ColorFromHex(0xFF, 0x22, 0x26, 0x2F);
        public static readonly System.Windows.Media.Color ElevatedHover = ColorFromHex(0xFF, 0x2C, 0x31, 0x3C);
        public static readonly System.Windows.Media.Color PressedBg = ColorFromHex(0xFF, 0x35, 0x3B, 0x48);
        public static readonly System.Windows.Media.Color BorderTranslucent = ColorFromHex(0x58, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color BorderTranslucentHover = ColorFromHex(0x74, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color BorderSpecularInner = ColorFromHex(0x38, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color AmbientRimOuter = ColorFromHex(0x52, 0x00, 0x00, 0x00);
        public static readonly System.Windows.Media.Color DividerHairline = ColorFromHex(0x1C, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color FocusRing = ColorFromHex(0xCC, 0x5C, 0xE2, 0xA8);

        // Dark WPF ContextMenu & Inline Confirmation surface tokens
        public static readonly System.Windows.Media.Color ContextMenuBg = ColorFromHex(0xFA, 0x1A, 0x1D, 0x24);
        public static readonly System.Windows.Media.Color ContextMenuBorder = ColorFromHex(0x38, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color ContextMenuHover = ColorFromHex(0xFF, 0x2C, 0x31, 0x3C);
        public static readonly System.Windows.Media.Color ConfirmCodeBg = ColorFromHex(0xFF, 0x12, 0x14, 0x1A);
        public static readonly System.Windows.Media.Color ConfirmCodeBorder = ColorFromHex(0x2A, 0xFF, 0xFF, 0xFF);

        // Floating Answer Card tokens (OKLCH calibrated dark glass, ScrollThumb >= 3.2:1 WCAG 2.2 non-text)
        public static readonly System.Windows.Media.Color AnswerCardBg = ColorFromHex(0xF8, 0x18, 0x1B, 0x22);
        public static readonly System.Windows.Media.Color AnswerActionBg = ColorFromHex(0x16, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color AnswerActionBorder = ColorFromHex(0x28, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color ScrollThumbBg = ColorFromHex(0x5C, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color ScrollThumbHover = ColorFromHex(0x85, 0xFF, 0xFF, 0xFF);

        // Studio Forge v16 Zero-Truncation Context & Activity Card + Transcript tokens (WCAG 2.2 AAA >= 7:1)
        public static readonly System.Windows.Media.Color ContextCardBg = ColorFromHex(0xFA, 0x17, 0x1B, 0x23);
        public static readonly System.Windows.Media.Color ContextCardSectionBg = ColorFromHex(0xFF, 0x1F, 0x24, 0x2E);
        public static readonly System.Windows.Media.Color ContextCardSectionBorder = ColorFromHex(0x30, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color ContextAwaitBg = ColorFromHex(0xFA, 0x26, 0x1E, 0x13);
        public static readonly System.Windows.Media.Color ContextAwaitBorder = ColorFromHex(0x88, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color ContextAwaitSectionBg = ColorFromHex(0xFF, 0x31, 0x26, 0x17);
        public static readonly System.Windows.Media.Color ContextStepDoneInk = ColorFromHex(0xFF, 0x6E, 0xE7, 0xB7);
        public static readonly System.Windows.Media.Color ContextStepActiveInk = ColorFromHex(0xFF, 0xF5, 0xF7, 0xFA);
        public static readonly System.Windows.Media.Color ContextStepPendingInk = ColorFromHex(0xFF, 0xB6, 0xBE, 0xCC);
        public static readonly System.Windows.Media.Color TranscriptSurfaceBg = ColorFromHex(0xFF, 0x1E, 0x23, 0x2D);
        public static readonly System.Windows.Media.Color TranscriptSurfaceBorder = ColorFromHex(0x2E, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color TranscriptInk = ColorFromHex(0xFF, 0xDC, 0xE1, 0xEA);
        public static readonly System.Windows.Media.Color SteeringCardBg = ColorFromHex(0xFF, 0x14, 0x28, 0x23);
        public static readonly System.Windows.Media.Color SteeringCardBorder = ColorFromHex(0x70, 0x45, 0xE3, 0xC3);
        public static readonly System.Windows.Media.Color DismissBtnHoverBg = ColorFromHex(0xFF, 0x3A, 0x22, 0x26);
        public static readonly System.Windows.Media.Color DismissBtnHoverBorder = ColorFromHex(0x80, 0xFF, 0x98, 0x95);

        public static readonly System.Windows.Media.Color InkPrimary = ColorFromHex(0xFF, 0xED, 0xEE, 0xF1);
        public static readonly System.Windows.Media.Color InkSecondary = ColorFromHex(0xFF, 0xC4, 0xC8, 0xD0);
        public static readonly System.Windows.Media.Color InkMuted = ColorFromHex(0xFF, 0xB2, 0xB8, 0xC4);

        // Mode 1: SmartHandsFree (Active Emerald)
        public static readonly System.Windows.Media.Color EmeraldFill = ColorFromHex(0xFF, 0x2D, 0xD4, 0x9A);
        public static readonly System.Windows.Media.Color EmeraldHover = ColorFromHex(0xFF, 0x3F, 0xDF, 0xA8);
        public static readonly System.Windows.Media.Color EmeraldInkDark = ColorFromHex(0xFF, 0x07, 0x1F, 0x17);
        public static readonly System.Windows.Media.Color EmeraldBright = ColorFromHex(0xFF, 0x5C, 0xE2, 0xA8);
        public static readonly System.Windows.Media.Color EmeraldSurface = ColorFromHex(0xFF, 0x16, 0x2B, 0x24);
        public static readonly System.Windows.Media.Color EmeraldBorder = ColorFromHex(0x66, 0x5C, 0xE2, 0xA8);
        public static readonly System.Windows.Media.Color EmeraldHalo = ColorFromHex(0x36, 0x2D, 0xD4, 0x9A);
        public static readonly System.Windows.Media.Color SelectionEmerald = ColorFromHex(0x58, 0x2D, 0xD4, 0x9A);

        // Mode 2: WakeWord (Calm Sage/Teal waiting state with soft border)
        public static readonly System.Windows.Media.Color WakeTealFill = ColorFromHex(0xFF, 0x2D, 0x9D, 0x8F);
        public static readonly System.Windows.Media.Color WakeTealHover = ColorFromHex(0xFF, 0x37, 0xB3, 0xA4);
        public static readonly System.Windows.Media.Color WakeTealInkDark = ColorFromHex(0xFF, 0x06, 0x1E, 0x1C);
        public static readonly System.Windows.Media.Color WakeTealBright = ColorFromHex(0xFF, 0x5E, 0xC9, 0xBC);
        public static readonly System.Windows.Media.Color WakeTealSurface = ColorFromHex(0xFF, 0x16, 0x28, 0x27);
        public static readonly System.Windows.Media.Color WakeTealSurfaceHover = ColorFromHex(0xFF, 0x1E, 0x35, 0x34);
        public static readonly System.Windows.Media.Color WakeTealBorder = ColorFromHex(0x7A, 0x2D, 0x9D, 0x8F);
        public static readonly System.Windows.Media.Color WakeTealHalo = ColorFromHex(0x34, 0x2D, 0x9D, 0x8F);

        // Mode 3: PushToTalk (Warm Active Recording Amber-Gold indicator)
        public static readonly System.Windows.Media.Color PttActiveFill = ColorFromHex(0xFF, 0xF5, 0x9E, 0x0B);
        public static readonly System.Windows.Media.Color PttActiveHover = ColorFromHex(0xFF, 0xFB, 0xB0, 0x2E);
        public static readonly System.Windows.Media.Color PttActiveInkDark = ColorFromHex(0xFF, 0x1F, 0x13, 0x03);
        public static readonly System.Windows.Media.Color PttActiveBright = ColorFromHex(0xFF, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color PttActiveSurface = ColorFromHex(0xFF, 0x2E, 0x21, 0x12);
        public static readonly System.Windows.Media.Color PttActiveSurfaceHover = ColorFromHex(0xFF, 0x3D, 0x2B, 0x17);
        public static readonly System.Windows.Media.Color PttActiveBorder = ColorFromHex(0x88, 0xF5, 0x9E, 0x0B);
        public static readonly System.Windows.Media.Color PttActiveHalo = ColorFromHex(0x3C, 0xF5, 0x9E, 0x0B);

        public static readonly System.Windows.Media.Color AmberBright = ColorFromHex(0xFF, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color AmberSurface = ColorFromHex(0xFF, 0x2B, 0x23, 0x16);
        public static readonly System.Windows.Media.Color AmberSurfaceHover = ColorFromHex(0xFF, 0x38, 0x2D, 0x1C);
        public static readonly System.Windows.Media.Color AmberBorder = ColorFromHex(0x66, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color AmberHalo = ColorFromHex(0x38, 0xFD, 0xC1, 0x5C);

        public static readonly System.Windows.Media.Color SkyBright = ColorFromHex(0xFF, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color SkySurface = ColorFromHex(0xFF, 0x16, 0x25, 0x30);
        public static readonly System.Windows.Media.Color SkySurfaceHover = ColorFromHex(0xFF, 0x1E, 0x33, 0x42);
        public static readonly System.Windows.Media.Color SkyBorder = ColorFromHex(0x66, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color SkyPillBorderHover = ColorFromHex(0x9E, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color SkyHalo = ColorFromHex(0x36, 0x7D, 0xD3, 0xFC);

        public static readonly System.Windows.Media.Color CoralBright = ColorFromHex(0xFF, 0xFF, 0x98, 0x95);
        public static readonly System.Windows.Media.Color CoralSurface = ColorFromHex(0xFF, 0x2B, 0x18, 0x1A);
        public static readonly System.Windows.Media.Color CoralSurfaceHover = ColorFromHex(0xFF, 0x3A, 0x20, 0x23);
        public static readonly System.Windows.Media.Color CoralBorder = ColorFromHex(0x66, 0xFF, 0x98, 0x95);

        // Active Dialog (emerald/cyan pulsing dot) vs Waiting (calm muted slate dot) & Calm Unheard Hint
        public static readonly System.Windows.Media.Color SlateDotMuted = ColorFromHex(0xFF, 0x8E, 0x99, 0xA8);
        public static readonly System.Windows.Media.Color DialogCyanDot = ColorFromHex(0xFF, 0x45, 0xE3, 0xC3);
        public static readonly System.Windows.Media.Color DialogCyanHalo = ColorFromHex(0x42, 0x45, 0xE3, 0xC3);
        public static readonly System.Windows.Media.Color CalmHintInk = ColorFromHex(0xFF, 0xB8, 0xD0, 0xE0);
        public static readonly System.Windows.Media.Color CalmHintSurface = ColorFromHex(0xFF, 0x1E, 0x26, 0x30);
        public static readonly System.Windows.Media.Color CalmHintBorder = ColorFromHex(0x5A, 0x94, 0xB8, 0xD0);

        // Studio Forge v10 Obsidian Dark Glass Screen Overlay & Highlight Tokens
        public static readonly System.Windows.Media.Color OverlayCalloutBg = ColorFromHex(0xF2, 0x16, 0x19, 0x22);
        public static readonly System.Windows.Media.Color OverlayCalloutBorder = ColorFromHex(0x48, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color OverlayHighlightEmerald = ColorFromHex(0xEE, 0x2D, 0xD4, 0x9A);
        public static readonly System.Windows.Media.Color OverlayHighlightEmeraldFill = ColorFromHex(0x22, 0x2D, 0xD4, 0x9A);
        public static readonly System.Windows.Media.Color OverlayHighlightSky = ColorFromHex(0xEE, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color OverlayHighlightSkyFill = ColorFromHex(0x22, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color OverlayHighlightAmber = ColorFromHex(0xEE, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color OverlayHighlightAmberFill = ColorFromHex(0x22, 0xFD, 0xC1, 0x5C);
        public static readonly System.Windows.Media.Color OverlayHighlightCoral = ColorFromHex(0xEE, 0xFF, 0x98, 0x95);
        public static readonly System.Windows.Media.Color OverlayHighlightCoralFill = ColorFromHex(0x22, 0xFF, 0x98, 0x95);
        public static readonly System.Windows.Media.Color OverlayHudBg = ColorFromHex(0xE8, 0x14, 0x17, 0x20);

        public static readonly System.Windows.Media.Color BadgeBg = ColorFromHex(0x18, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color BadgeBorder = ColorFromHex(0x2E, 0xFF, 0xFF, 0xFF);

        // Studio Forge v5.2 v17 AppShell neutral surface, border, ink & role badge tokens (WCAG 2.2 AAA + APCA >= 60)
        public static readonly System.Windows.Media.Color AppCanvasBg = ColorFromHex(0xFF, 0x0D, 0x10, 0x15);
        public static readonly System.Windows.Media.Color AppSidebarBg = ColorFromHex(0xFF, 0x11, 0x15, 0x1C);
        public static readonly System.Windows.Media.Color AppSurfaceBg = ColorFromHex(0xFF, 0x14, 0x18, 0x20);
        public static readonly System.Windows.Media.Color AppSurfaceHover = ColorFromHex(0xFF, 0x1C, 0x22, 0x2D);
        public static readonly System.Windows.Media.Color AppSurfaceSubtle = ColorFromHex(0xFF, 0x19, 0x1E, 0x28);

        public static readonly System.Windows.Media.Color AppBorderHairline = ColorFromHex(0x18, 0xFF, 0xFF, 0xFF);
        public static readonly System.Windows.Media.Color AppBorderControl = ColorFromHex(0xFF, 0x61, 0x6C, 0x7F);
        public static readonly System.Windows.Media.Color AppBorderControlHover = ColorFromHex(0xFF, 0x76, 0x83, 0x99);

        public static readonly System.Windows.Media.Color AppInkPrimary = ColorFromHex(0xFF, 0xF4, 0xF6, 0xF9);
        public static readonly System.Windows.Media.Color AppInkSecondary = ColorFromHex(0xFF, 0xB4, 0xBC, 0xC8);
        public static readonly System.Windows.Media.Color AppInkMuted = ColorFromHex(0xFF, 0xAE, 0xB7, 0xC6);

        public static readonly System.Windows.Media.Color RolePrimarySurface = ColorFromHex(0xFF, 0x14, 0x28, 0x22);
        public static readonly System.Windows.Media.Color RolePrimaryInk = ColorFromHex(0xFF, 0x5C, 0xE2, 0xA8);
        public static readonly System.Windows.Media.Color RoleTelegramSurface = ColorFromHex(0xFF, 0x14, 0x25, 0x30);
        public static readonly System.Windows.Media.Color RoleTelegramInk = ColorFromHex(0xFF, 0x7D, 0xD3, 0xFC);
        public static readonly System.Windows.Media.Color RoleBackupSurface = ColorFromHex(0xFF, 0x28, 0x16, 0x19);
        public static readonly System.Windows.Media.Color RoleBackupInk = ColorFromHex(0xFF, 0xFF, 0x98, 0x95);
        public static readonly System.Windows.Media.Color RoleWorkSurface = ColorFromHex(0xFF, 0x1E, 0x24, 0x30);
        public static readonly System.Windows.Media.Color RoleWorkInk = ColorFromHex(0xFF, 0xD0, 0xD7, 0xE4);

        public static readonly System.Windows.Media.FontFamily UiFont =
            new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");

        public static readonly System.Windows.Media.FontFamily MonoFont =
            new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Courier New");

        public static readonly System.Windows.Media.LinearGradientBrush TopSpecularBrush = CreateTopSpecularBrush();

        public static readonly System.Windows.Media.Geometry SendIconGeometry =
            FreezeGeometry("M 8 12.5 L 8 3.5 M 4.25 7.25 L 8 3.5 L 11.75 7.25");

        public static readonly System.Windows.Media.Geometry MicIconGeometry =
            FreezeGeometry(
                "M 9 2.0 C 7.62 2.0 6.5 3.12 6.5 4.5 L 6.5 9.0 C 6.5 10.38 7.62 11.5 9 11.5 C 10.38 11.5 11.5 10.38 11.5 9.0 L 11.5 4.5 C 11.5 3.12 10.38 2.0 9 2.0 Z " +
                "M 4.25 8.5 C 4.25 11.12 6.38 13.25 9 13.25 C 11.62 13.25 13.75 11.12 13.75 8.5 " +
                "M 9 13.25 L 9 15.8 M 6.75 15.8 L 11.25 15.8");

        public static readonly System.Windows.Media.Geometry CompactMicIconGeometry =
            FreezeGeometry(
                "M 7 1.75 C 5.9 1.75 5.0 2.65 5.0 3.75 L 5.0 7.0 C 5.0 8.1 5.9 9.0 7 9.0 C 8.1 9.0 9.0 8.1 9.0 7.0 L 9.0 3.75 C 9.0 2.65 8.1 1.75 7 1.75 Z " +
                "M 3.3 6.7 C 3.3 8.75 4.95 10.4 7 10.4 C 9.05 10.4 10.7 8.75 10.7 6.7 " +
                "M 7 10.4 L 7 12.35 M 5.25 12.35 L 8.75 12.35");

        public static readonly System.Windows.Media.Geometry MicOffIconGeometry =
            FreezeGeometry(
                "M 5.0 5.0 L 5.0 3.75 C 5.0 2.65 5.9 1.75 7.0 1.75 C 8.1 1.75 9.0 2.65 9.0 3.75 L 9.0 6.8 " +
                "M 5.0 7.0 C 5.0 8.1 5.9 9.0 7.0 9.0 C 7.45 9.0 7.87 8.85 8.2 8.6 " +
                "M 3.3 6.7 C 3.3 8.75 4.95 10.4 7.0 10.4 C 7.95 10.4 8.82 10.05 9.48 9.48 " +
                "M 10.7 6.7 C 10.7 7.15 10.62 7.58 10.47 7.98 " +
                "M 7.0 10.4 L 7.0 12.35 M 5.25 12.35 L 8.75 12.35 " +
                "M 2.1 2.1 L 11.9 11.9");

        public static readonly System.Windows.Media.Geometry MicOffLargeIconGeometry =
            FreezeGeometry(
                "M 6.5 6.4 L 6.5 4.5 C 6.5 3.12 7.62 2.0 9.0 2.0 C 10.38 2.0 11.5 3.12 11.5 4.5 L 11.5 8.8 " +
                "M 6.5 9.0 C 6.5 10.38 7.62 11.5 9.0 11.5 C 9.58 11.5 10.12 11.30 10.55 10.97 " +
                "M 4.25 8.5 C 4.25 11.12 6.38 13.25 9.0 13.25 C 10.22 13.25 11.34 12.79 12.18 12.04 " +
                "M 13.75 8.5 C 13.75 9.15 13.62 9.77 13.38 10.33 " +
                "M 9.0 13.25 L 9.0 15.8 M 6.75 15.8 L 11.25 15.8 " +
                "M 2.5 2.5 L 15.5 15.5");

        public static readonly System.Windows.Media.Geometry HelpIconGeometry =
            FreezeGeometry(
                "M 4.8 4.85 C 4.8 3.55 5.78 2.6 7.05 2.6 C 8.32 2.6 9.25 3.48 9.25 4.65 " +
                "C 9.25 5.75 8.45 6.28 7.65 6.78 C 7.22 7.05 7.0 7.42 7.0 8.15 " +
                "M 7.0 10.85 L 7.0 11.15");

        public static readonly System.Windows.Media.Geometry ChevronDownSmallGeometry =
            FreezeGeometry("M 2.5 3.75 L 5.0 6.5 L 7.5 3.75");

        public static readonly System.Windows.Media.Geometry HideIconGeometry =
            FreezeGeometry("M 3.5 7 L 10.5 7");

        public static readonly System.Windows.Media.Geometry CopyIconGeometry =
            FreezeGeometry(
                "M 9.25 4.5 L 9.25 3.25 C 9.25 2.56 8.69 2.0 8.0 2.0 L 3.25 2.0 C 2.56 2.0 2.0 2.56 2.0 3.25 " +
                "L 2.0 8.0 C 2.0 8.69 2.56 9.25 3.25 9.25 L 4.5 9.25 " +
                "M 6.0 4.75 L 10.75 4.75 C 11.44 4.75 12.0 5.31 12.0 6.0 L 12.0 10.75 C 12.0 11.44 11.44 12.0 10.75 12.0 " +
                "L 6.0 12.0 C 5.31 12.0 4.75 11.44 4.75 10.75 L 4.75 6.0 C 4.75 5.31 5.31 4.75 6.0 4.75 Z");

        public static readonly System.Windows.Media.Geometry CheckIconGeometry =
            FreezeGeometry("M 3.25 7.25 L 5.85 9.85 L 10.75 4.35");

        public static readonly System.Windows.Media.Geometry CloseIconGeometry =
            FreezeGeometry("M 3.25 3.25 L 8.75 8.75 M 8.75 3.25 L 3.25 8.75");

        public static readonly System.Windows.Media.Geometry PinIconGeometry =
            FreezeGeometry(
                "M 5.0 2.5 L 9.0 2.5 " +
                "M 5.5 2.5 L 5.5 5.9 L 4.0 8.0 L 10.0 8.0 L 8.5 5.9 L 8.5 2.5 " +
                "M 7.0 8.0 L 7.0 11.8");

        public static readonly System.Windows.Media.Geometry RetryIconGeometry =
            FreezeGeometry(
                "M 10.85 8.40 A 4.1 4.1 0 1 1 10.36 4.65 " +
                "M 10.55 2.35 L 10.36 4.65 L 8.05 4.75");

        public static readonly System.Windows.Media.Geometry EditIconGeometry =
            FreezeGeometry(
                "M 9.6 2.6 L 11.4 4.4 L 5.1 10.7 L 2.7 11.3 L 3.3 8.9 Z " +
                "M 8.3 3.9 L 10.1 5.7");

        public static readonly System.Windows.Media.Geometry KeyboardIconGeometry =
            FreezeGeometry(
                "M 3.2 4.0 L 12.8 4.0 C 13.46 4.0 14.0 4.54 14.0 5.2 L 14.0 10.8 C 14.0 11.46 13.46 12.0 12.8 12.0 " +
                "L 3.2 12.0 C 2.54 12.0 2.0 11.46 2.0 10.8 L 2.0 5.2 C 2.0 4.54 2.54 4.0 3.2 4.0 Z " +
                "M 4.4 6.75 L 5.2 6.75 M 7.6 6.75 L 8.4 6.75 M 10.8 6.75 L 11.6 6.75 " +
                "M 5.4 9.5 L 10.6 9.5");

        public static readonly System.Windows.Media.Geometry SettingsIconGeometry =
            FreezeGeometry(
                "M 2.5 4.5 L 3.6 4.5 M 6.4 4.5 L 11.5 4.5 " +
                "M 5.0 3.1 A 1.4 1.4 0 1 0 5.0 5.9 A 1.4 1.4 0 1 0 5.0 3.1 " +
                "M 2.5 9.5 L 7.6 9.5 M 10.4 9.5 L 11.5 9.5 " +
                "M 9.0 8.1 A 1.4 1.4 0 1 0 9.0 10.9 A 1.4 1.4 0 1 0 9.0 8.1");

        public static readonly System.Windows.Media.Geometry ChevronLeftGeometry =
            FreezeGeometry("M 8.25 3.5 L 4.5 7.0 L 8.25 10.5");

        public static readonly System.Windows.Media.Geometry ChevronRightGeometry =
            FreezeGeometry("M 5.75 3.5 L 9.5 7.0 L 5.75 10.5");

        public static readonly System.Windows.Media.Geometry ShieldAlertGeometry =
            FreezeGeometry(
                "M 7.0 1.8 L 12.0 3.5 L 12.0 7.1 C 12.0 9.9 9.8 11.7 7.0 12.6 C 4.2 11.7 2.0 9.9 2.0 7.1 L 2.0 3.5 Z " +
                "M 7.0 4.9 L 7.0 7.9 M 7.0 9.8 L 7.0 10.1");

        public static readonly System.Windows.Media.Geometry UpdateArrowIconGeometry =
            FreezeGeometry(
                "M 7.0 2.25 L 7.0 9.15 " +
                "M 4.25 6.5 L 7.0 9.35 L 9.75 6.5 " +
                "M 3.0 11.5 L 11.0 11.5");

        // Studio Forge v5.2 v17 AppShell & Account Graph vector geometries (14x14 stroke-calibrated, frozen)
        public static readonly System.Windows.Media.Geometry NavAiIconGeometry =
            FreezeGeometry(
                "M 6.2 3.0 C 6.5 5.9 7.7 7.1 10.6 7.4 C 7.7 7.7 6.5 8.9 6.2 11.8 C 5.9 8.9 4.7 7.7 1.8 7.4 C 4.7 7.1 5.9 5.9 6.2 3.0 Z " +
                "M 10.8 1.7 L 10.8 4.3 M 9.5 3.0 L 12.1 3.0");

        public static readonly System.Windows.Media.Geometry NavCliIconGeometry =
            FreezeGeometry(
                "M 3.0 2.5 L 11.0 2.5 C 11.69 2.5 12.25 3.06 12.25 3.75 L 12.25 10.25 C 12.25 10.94 11.69 11.5 11.0 11.5 " +
                "L 3.0 11.5 C 2.31 11.5 1.75 10.94 1.75 10.25 L 1.75 3.75 C 1.75 3.06 2.31 2.5 3.0 2.5 Z " +
                "M 4.1 5.3 L 6.3 7.0 L 4.1 8.7 " +
                "M 7.3 8.7 L 9.9 8.7");

        public static readonly System.Windows.Media.Geometry NavVoiceIconGeometry =
            FreezeGeometry(
                "M 7.0 1.8 C 5.9 1.8 5.0 2.7 5.0 3.8 L 5.0 6.8 C 5.0 7.9 5.9 8.8 7.0 8.8 C 8.1 8.8 9.0 7.9 9.0 6.8 L 9.0 3.8 C 9.0 2.7 8.1 1.8 7.0 1.8 Z " +
                "M 3.2 6.6 A 3.8 3.8 0 0 0 10.8 6.6 " +
                "M 7.0 10.4 L 7.0 12.2 M 5.0 12.2 L 9.0 12.2");

        public static readonly System.Windows.Media.Geometry NavProfileIconGeometry =
            FreezeGeometry(
                "M 7.0 2.2 A 2.3 2.3 0 1 0 7.0 6.8 A 2.3 2.3 0 1 0 7.0 2.2 Z " +
                "M 2.5 12.0 C 2.5 9.6 4.4 8.4 7.0 8.4 C 9.6 8.4 11.5 9.6 11.5 12.0");

        public static readonly System.Windows.Media.Geometry NavUpdateIconGeometry =
            FreezeGeometry(
                "M 7.0 2.0 L 7.0 8.8 " +
                "M 4.4 6.2 L 7.0 8.8 L 9.6 6.2 " +
                "M 2.4 9.0 L 2.4 10.75 C 2.4 11.44 2.96 12.0 3.65 12.0 L 10.35 12.0 C 11.04 12.0 11.6 11.44 11.6 10.75 L 11.6 9.0");

        public static readonly System.Windows.Media.Geometry StarPrimaryGeometry =
            FreezeGeometry(
                "M 7.0 2.1 L 8.32 5.38 L 11.85 5.62 L 9.14 7.90 L 10.00 11.33 L 7.0 9.45 L 4.00 11.33 L 4.86 7.90 L 2.15 5.62 L 5.68 5.38 Z");

        public static readonly System.Windows.Media.Geometry BanBackupGeometry =
            FreezeGeometry(
                "M 7.0 2.2 A 4.8 4.8 0 1 0 7.0 11.8 A 4.8 4.8 0 1 0 7.0 2.2 Z " +
                "M 3.61 3.61 L 10.39 10.39");

        public static readonly System.Windows.Media.Geometry PhoneIconGeometry =
            FreezeGeometry(
                "M 11.5 9.4 L 11.5 10.8 C 11.5 11.4 11.0 11.9 10.4 11.9 C 5.8 11.6 2.4 8.2 2.1 3.6 " +
                "C 2.1 3.0 2.6 2.5 3.2 2.5 L 4.6 2.5 C 5.1 2.5 5.5 2.85 5.6 3.35 L 5.95 4.85 " +
                "C 6.05 5.25 5.9 5.65 5.6 5.9 L 4.85 6.55 C 5.45 7.75 6.25 8.55 7.45 9.15 " +
                "L 8.1 8.4 C 8.35 8.1 8.75 7.95 9.15 8.05 L 10.65 8.4 C 11.15 8.5 11.5 8.9 11.5 9.4 Z");

        public static readonly System.Windows.Media.Geometry MailIconGeometry =
            FreezeGeometry(
                "M 3.0 3.0 L 11.0 3.0 C 11.66 3.0 12.2 3.54 12.2 4.2 L 12.2 9.8 C 12.2 10.46 11.66 11.0 11.0 11.0 " +
                "L 3.0 11.0 C 2.34 11.0 1.8 10.46 1.8 9.8 L 1.8 4.2 C 1.8 3.54 2.34 3.0 3.0 3.0 Z " +
                "M 2.2 4.2 L 7.0 7.6 L 11.8 4.2");

        public static readonly System.Windows.Media.Geometry TrashIconGeometry =
            FreezeGeometry(
                "M 2.2 4.0 L 11.8 4.0 " +
                "M 5.2 4.0 L 5.2 2.9 C 5.2 2.4 5.6 2.0 6.1 2.0 L 7.9 2.0 C 8.4 2.0 8.8 2.4 8.8 2.9 L 8.8 4.0 " +
                "M 3.3 4.0 L 3.9 11.0 C 3.95 11.55 4.42 12.0 5.0 12.0 L 9.0 12.0 C 9.58 12.0 10.05 11.55 10.1 11.0 L 10.7 4.0 " +
                "M 5.75 6.3 L 5.75 9.7 M 8.25 6.3 L 8.25 9.7");

        public static readonly System.Windows.Media.Geometry PlusIconGeometry =
            FreezeGeometry("M 7.0 2.5 L 7.0 11.5 M 2.5 7.0 L 11.5 7.0");

        public static readonly System.Windows.Media.Geometry LockVaultGeometry =
            FreezeGeometry(
                "M 4.5 6.2 L 4.5 4.3 A 2.5 2.5 0 0 1 9.5 4.3 L 9.5 6.2 " +
                "M 3.8 6.2 L 10.2 6.2 C 10.86 6.2 11.4 6.74 11.4 7.4 L 11.4 10.7 C 11.4 11.36 10.86 11.9 10.2 11.9 " +
                "L 3.8 11.9 C 3.14 11.9 2.6 11.36 2.6 10.7 L 2.6 7.4 C 2.6 6.74 3.14 6.2 3.8 6.2 Z " +
                "M 7.0 8.5 L 7.0 9.6");

        public static System.Windows.Media.Color ColorFromHex(byte a, byte r, byte g, byte b)
        {
            return System.Windows.Media.Color.FromArgb(a, r, g, b);
        }

        public static System.Windows.Media.SolidColorBrush Brush(System.Windows.Media.Color c)
        {
            uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | (uint)c.B;
            lock (BrushCacheLock)
            {
                System.Windows.Media.SolidColorBrush cached;
                if (BrushCache.TryGetValue(key, out cached))
                {
                    return cached;
                }
                var b = new System.Windows.Media.SolidColorBrush(c);
                b.Freeze();
                BrushCache[key] = b;
                return b;
            }
        }

        public static System.Windows.Media.Pen FrozenPen(System.Windows.Media.Color c, double thickness)
        {
            var pen = new System.Windows.Media.Pen(Brush(c), thickness);
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
            pen.Freeze();
            return pen;
        }

        private static System.Windows.Media.LinearGradientBrush CreateTopSpecularBrush()
        {
            var brush = new System.Windows.Media.LinearGradientBrush();
            brush.StartPoint = new System.Windows.Point(0.0, 0.5);
            brush.EndPoint = new System.Windows.Point(1.0, 0.5);
            brush.GradientStops.Add(new GradientStop(ColorFromHex(0x00, 0xFF, 0xFF, 0xFF), 0.05));
            brush.GradientStops.Add(new GradientStop(ColorFromHex(0x46, 0xFF, 0xFF, 0xFF), 0.50));
            brush.GradientStops.Add(new GradientStop(ColorFromHex(0x00, 0xFF, 0xFF, 0xFF), 0.95));
            brush.Freeze();
            return brush;
        }

        private static System.Windows.Media.Geometry FreezeGeometry(string data)
        {
            System.Windows.Media.Geometry geom = System.Windows.Media.Geometry.Parse(data);
            if (geom.CanFreeze && !geom.IsFrozen)
            {
                geom.Freeze();
            }
            return geom;
        }
    }
}
