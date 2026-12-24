using Avalonia.Media;

namespace Freehand.Agents.Avalonia.Models;

/// <summary>Общие контуры Freehand на сетке 24 × 24. Кисть задаёт элемент управления.</summary>
public static class Icons
{
    public static Geometry NewSession { get; } = Geometry.Parse("M8 19L3 22V8Q3 4 7 4H17Q21 4 21 8V15Q21 19 17 19ZM9 11.5H15M12 8.5V14.5");
    public static Geometry Environment { get; } = Geometry.Parse("M3 7H6M12 7H21M3 17H12M18 17H21M6 7a3 3 0 1 0 6 0a3 3 0 1 0 -6 0ZM12 17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0Z");
    public static Geometry Models { get; } = Geometry.Parse("M2 8L12 3L22 8L12 13ZM2 12L12 17L22 12M2 16L12 21L22 16");
    public static Geometry Memory { get; } = Geometry.Parse("M7 3H19V21H7Q4 21 4 18V6Q4 3 7 3ZM4 18Q4 15 7 15H19M9 3V15M13 8H15");
    public static Geometry Cache { get; } = Geometry.Parse("M4 6C4 2 20 2 20 6C20 10 4 10 4 6ZM4 6V18C4 22 20 22 20 18V6M4 12C4 16 20 16 20 12");
    public static Geometry Mcp { get; } = Geometry.Parse("M8 8V3M16 8V3M5 8H19M6 8V12A6 6 0 0 0 18 12V8M12 18V22");
    public static Geometry Agents { get; } = Geometry.Parse("M3 9H9V15H3ZM15 3H21V9H15ZM15 15H21V21H15ZM9 12H12V6H15M12 12V18H15");
    public static Geometry Skills { get; } = Geometry.Parse("M10 4Q11 12 19 13Q11 14 10 22Q9 14 1.5 13Q9 12 10 4ZM19 2V8M16 5H22");
    public static Geometry Sandbox { get; } = Geometry.Parse("M12 2Q16 5 20 5V11Q20 18 12 22Q4 18 4 11V5Q8 5 12 2ZM8.5 12L11 14.5L16 9.5");
    public static Geometry Logs { get; } = Geometry.Parse("M6 4h12q3 0 3 3v10q0 3 -3 3h-12q-3 0 -3 -3v-10q0 -3 3 -3ZM7 9L10 12L7 15M13 15H17");
    public static Geometry Sessions { get; } = Geometry.Parse("M3 11A9 9 0 1 1 5 18M3 5V11H9M12 7V12L15 14");
    public static Geometry Voice { get; } = Geometry.Parse("M9 5A3 3 0 0 1 15 5V12A3 3 0 0 1 9 12ZM5 11V12A7 7 0 0 0 19 12V11M12 19V22");
    public static Geometry Theme { get; } = Geometry.Parse("M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0ZM12 3V21M16 5V19");
    public static Geometry Folder { get; } = Geometry.Parse("M3 18V6Q3 4 5 4H9L12 7H19Q21 7 21 9V18Q21 20 19 20H5Q3 20 3 18Z");
    public static Geometry Hooks { get; } = Geometry.Parse("M3.5 6a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0 -5 0ZM15.5 6a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0 -5 0ZM3.5 18a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0 -5 0ZM6 8.5V15.5M18 8.5Q18 13 12 13T6 16");
    public static Geometry Settings { get; } = Geometry.Parse("M10 2H14L15 5L17 6L20 5.5L22 9L20 11V13L22 15L20 18.5L17 18L15 19L14 22H10L9 19L7 18L4 18.5L2 15L4 13V11L2 9L4 5.5L7 6L9 5ZM8.5 12a3.5 3.5 0 1 0 7 0a3.5 3.5 0 1 0 -7 0Z");
    public static Geometry Menu { get; } = Geometry.Parse("M6 4h12q3 0 3 3v10q0 3 -3 3h-12q-3 0 -3 -3v-10q0 -3 3 -3ZM9 4V20");
    public static Geometry Send { get; } = Geometry.Parse("M3 11L21 3L14 21L11 13ZM11 13L21 3");
    public static Geometry Stop { get; } = Geometry.Parse("M8 5h8q3 0 3 3v8q0 3 -3 3h-8q-3 0 -3 -3v-8q0 -3 3 -3Z");
    public static Geometry Edit { get; } = Geometry.Parse("M4 16L16 4Q18 2 20 4Q22 6 20 8L8 20L3 21ZM14 6L18 10");
    public static Geometry Delete { get; } = Geometry.Parse("M3 6H21M9 6V3H15V6M6 6L7 19Q7 21 9 21H15Q17 21 17 19L18 6M10 10V16M14 10V16");
    public static Geometry Refresh { get; } = Geometry.Parse("M4 10A8 8 0 0 1 19 8L21 10M21 5V10H16M20 14A8 8 0 0 1 5 16L3 14M3 19V14H8");
    public static Geometry Archive { get; } = Geometry.Parse("M4.5 4h15q1.5 0 1.5 1.5v2q0 1.5 -1.5 1.5h-15q-1.5 0 -1.5 -1.5v-2q0 -1.5 1.5 -1.5ZM5 9V18Q5 20 7 20H17Q19 20 19 18V9M10 13H14");
    public static Geometry Close { get; } = Geometry.Parse("M6 6L18 18M6 18L18 6");
    public static Geometry Allow { get; } = Geometry.Parse("M4 12L10 18L20 6");
    public static Geometry Speech { get; } = Geometry.Parse("M3 9H7L12 5V19L7 15H3ZM16 9Q19 12 16 15M19 6Q25 12 19 18");
    public static Geometry Add { get; } = Geometry.Parse("M5 12H19M12 5V19");
    public static Geometry Install { get; } = Geometry.Parse("M12 3V15M7 10L12 15L17 10M4 19H20");
}
