using System.Windows.Media;

namespace PocketPlayer;

// Adapted from Lucide 0.468.0. See Assets/Lucide-LICENSE.txt.
internal static partial class ToolbarIcons
{
    internal static readonly Geometry AudioWaveform = Parse("M2 13a2 2 0 0 0 2-2V7a2 2 0 0 1 4 0v13a2 2 0 0 0 4 0V4a2 2 0 0 1 4 0v13a2 2 0 0 0 4 0v-4a2 2 0 0 1 2-2");
    internal static readonly Geometry Camera = Parse("M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3z M 9,13 A 3,3 0 0 1 15,13 A 3,3 0 0 1 9,13 Z");
    internal static readonly Geometry FolderOpen = Parse("m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2");
    internal static readonly Geometry Link = Parse("M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71 M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71");
    internal static readonly Geometry List = Parse("M3 12h.01 M3 18h.01 M3 6h.01 M8 12h13 M8 18h13 M8 6h13");
    internal static readonly Geometry Maximize = Parse("M8 3H5a2 2 0 0 0-2 2v3 M21 8V5a2 2 0 0 0-2-2h-3 M3 16v3a2 2 0 0 0 2 2h3 M16 21h3a2 2 0 0 0 2-2v-3");
    internal static readonly Geometry Minimize = Parse("M8 3v3a2 2 0 0 1-2 2H3 M21 8h-3a2 2 0 0 1-2-2V3 M3 16h3a2 2 0 0 1 2 2v3 M16 21v-3a2 2 0 0 1 2-2h3");
    internal static readonly Geometry Pause = Parse("M 15,4 H 17 A 1,1 0 0 1 18,5 V 19 A 1,1 0 0 1 17,20 H 15 A 1,1 0 0 1 14,19 V 5 A 1,1 0 0 1 15,4 Z M 7,4 H 9 A 1,1 0 0 1 10,5 V 19 A 1,1 0 0 1 9,20 H 7 A 1,1 0 0 1 6,19 V 5 A 1,1 0 0 1 7,4 Z");
    internal static readonly Geometry Play = Parse("M 6 3 20 12 6 21 6 3 Z");
    internal static readonly Geometry Repeat = Parse("M17 2l4 4-4 4 M3 11v-1a4 4 0 0 1 4-4h14 M7 22l-4-4 4-4 M21 13v1a4 4 0 0 1-4 4H3");
    internal static readonly Geometry SkipBack = Parse("M 19 20 9 12 19 4 19 20 Z M 5,19 L 5,5");
    internal static readonly Geometry SkipForward = Parse("M 5 4 15 12 5 20 5 4 Z M 19,5 L 19,19");
    internal static readonly Geometry Square = Parse("M 5,3 H 19 A 2,2 0 0 1 21,5 V 19 A 2,2 0 0 1 19,21 H 5 A 2,2 0 0 1 3,19 V 5 A 2,2 0 0 1 5,3 Z");
    internal static readonly Geometry Volume2 = Parse("M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298z M16 9a5 5 0 0 1 0 6 M19.364 18.364a9 9 0 0 0 0-12.728");
    internal static readonly Geometry VolumeX = Parse("M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298z M 22,9 L 16,15 M 16,9 L 22,15");
}
