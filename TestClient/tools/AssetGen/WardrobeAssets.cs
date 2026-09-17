using System.Text.Json;

// 신규 번호만 전개한다. 팔·몸통·다리의 기존 페이퍼돌 좌표는 바꾸지 않는다.
internal static class WardrobeAssets
{
    internal sealed record Theme(int Variant, string Name, int Style, string Base, string Trim, string Light,
        int Level, bool Shop, string WeaponName, int WeaponStyle);
    internal sealed record ExtraWeapon(int Variant, int Theme, string Name, int Style, int Level);
    internal sealed record Design(Theme[] Themes, ExtraWeapon[] ExtraWeapons);
    private const string Ink = "#263240";

    public static void Materialize(string root)
    {
        var design = JsonSerializer.Deserialize<Design>(File.ReadAllText(Path.Combine(root, "Assets", "wardrobe-design.json")))!;
        if (!design.Themes.Select(t => t.Variant).Order().SequenceEqual(Enumerable.Range(9, 16))
            || !design.ExtraWeapons.Select(w => w.Variant).Order().SequenceEqual(Enumerable.Range(28, 9)))
            throw new InvalidDataException("복장 9~24·추가 무기 28~36 범위만 전개한다. 기존 원본 번호를 덮어쓸 수 없다.");
        var files = new SortedDictionary<string, string>();
        void Add(string key, string body, int size = 200)
        {
            int height = size == 200 ? 320 : size;
            files.Add(key + ".svg", $"<!-- wardrobe-design: {key} -->\n<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{height}\" viewBox=\"0 0 {size} {height}\">{body}</svg>\n");
        }
        foreach (var theme in design.Themes)
        {
            foreach (string slot in new[] { "hat", "top", "bottom", "shield" })
            {
                string front = Armor(slot, theme, false);
                Add($"{slot}_{theme.Variant}", front);
                Add($"{slot}_{theme.Variant}_back", Armor(slot, theme, true));
                Add($"side_{slot}_{theme.Variant}", SideArmor(slot, theme));
                var box = slot switch { "hat" => "53 3 94 86", "top" => "32 88 136 110", "bottom" => "64 194 72 116", _ => "116 125 78 105" };
                int code = (slot switch { "hat" => 2100, "top" => 2200, "bottom" => 2300, _ => 2400 }) + theme.Variant;
                Add($"icon_item_{code}", Icon(front, box), 64);
            }
            foreach (bool gem in new[] { false, true })
            {
                string icon = Trinket(theme, gem);
                Add($"icon_{(gem ? "gem" : "accessory")}_{theme.Variant}", icon, 64);
                Add($"icon_item_{(gem ? 2700 : 2600) + theme.Variant}", icon, 64);
            }
            AddWeapon(theme.Variant + 3, theme.WeaponStyle, theme);
        }
        foreach (var weapon in design.ExtraWeapons) AddWeapon(weapon.Variant, weapon.Style, design.Themes.Single(theme => theme.Variant == weapon.Theme));
        void AddWeapon(int variant, int style, Theme theme)
        {
            string body = Weapon(style, theme);
            Add($"weapon_{variant}", body);
            Add($"weapon_{variant}_back", body + P("M46 206L56 212M46 213L56 219", "none", theme.Trim));
            Add($"side_weapon_{variant}", $"<g transform=\"translate(49 0) scale(.86 1)\">{body}</g>");
            Add($"weapon_{variant}_attack", $"<g opacity=\".35\">{P("M14 171Q8 112 73 101M19 171Q16 126 70 114", "none", theme.Light, 5)}</g>" + body);
            Add($"icon_item_{2500 + variant}", Icon(body, "0 96 101 170"), 64);
        }
        foreach (var (name, svg) in files)
        {
            string path = Path.Combine(root, "Assets", "svg", name);
            if (!File.Exists(path) || File.ReadAllText(path) != svg) File.WriteAllText(path, svg);
        }
        File.WriteAllText(Path.Combine(root, "Assets", "wardrobe-manifest.json"), JsonSerializer.Serialize(
            new { source = "wardrobe-design.json", files = files.Keys, assetCount = files.Count }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"복장 확장: 테마 {design.Themes.Length}, 추가 무기 {design.Themes.Length + design.ExtraWeapons.Length}, SVG {files.Count}개다.");
    }

    private static string P(string d, string fill, string stroke = Ink, int width = 2)
        => $"<path d=\"{d}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{width}\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>";
    private static string R(int x, int y, int w, int h, string fill, int round = 3)
        => $"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" rx=\"{round}\" fill=\"{fill}\" stroke=\"{Ink}\" stroke-width=\"2\"/>";
    private static string C(int x, int y, int radius, string fill, string stroke = Ink)
        => $"<circle cx=\"{x}\" cy=\"{y}\" r=\"{radius}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"2\"/>";
    private static string Icon(string body, string viewBox)
        => $"<svg x=\"4\" y=\"4\" width=\"56\" height=\"56\" viewBox=\"{viewBox}\">{body}</svg>";

    private static string Emblem(Theme t, int x, int y, double scale = 1)
    {
        string art = (t.Style % 8) switch
        {
            0 => P("M-12 0Q-6-10 0 0T12 0M-12 7Q-6-3 0 7T12 7", "none", t.Trim, 3),
            1 => P("M7-13A14 14 0 1 0 7 13A11 11 0 0 1 7-13Z", t.Trim),
            2 => P("M0-15L4-5 14-4 6 3 9 14 0 8-9 14-6 3-14-4-4-5Z", t.Trim),
            3 => P("M0-16Q19-4 0 16Q-19-4 0-16Z", t.Trim) + P("M0-9V10M0 2L7-4", "none", t.Base),
            4 => P("M0-15L12 0 0 15-12 0Z", t.Trim) + C(0, 0, 4, t.Light),
            5 => P("M0 13V-13M0 0L-12-9M0 0L12-9M-9-7V-14M9-7V-14", "none", t.Trim, 3),
            6 => R(-9, -9, 18, 18, t.Trim) + C(0, 0, 5, t.Base),
            _ => C(0, 0, 8, t.Trim) + P("M0-17V-12M0 12V17M-17 0H-12M12 0H17M-12-12L-8-8M8 8L12 12M12-12L8-8M-8 8L-12 12", "none", t.Trim, 3),
        };
        return $"<g transform=\"translate({x} {y}) scale({scale})\">{art}</g>";
    }

    private static string Armor(string slot, Theme t, bool back)
    {
        string b = t.Base, a = t.Trim, l = t.Light;
        if (slot == "hat")
        {
            string shape = t.Style switch
            {
                0 => P("M57 68L69 38 95 53 128 32 143 67 103 79Z", b) + P("M63 65L102 70 134 61", "none", a, 4),
                1 => P("M65 83Q58 22 100 12Q142 22 135 83L121 78Q123 42 100 37Q77 42 79 78Z", b),
                2 => P("M69 76V36L88 20H112L131 36V76L119 83H81Z", b) + P("M100 20V77M72 41H128", "none", a, 4),
                3 => P("M67 78L74 36 91 29 100 12 109 29 126 36 133 78Z", b) + P("M77 37L60 14 63 47M123 37L140 14 137 47", a),
                4 => P("M65 72Q53 34 86 27Q126 8 137 44L133 75Z", b) + P("M64 51Q102 66 134 40M66 62Q105 75 133 54", "none", a, 5),
                5 => P("M68 78L69 39Q100 20 131 39L133 78Z", b) + P("M70 41L58 28 63 12M130 41L142 28 137 12M59 28L47 22M141 28L153 22", "none", a, 5) + R(64, 63, 72, 15, l),
                6 => P("M68 75L70 33 100 23 130 33 135 69 118 79Z", b) + R(70, 44, 60, 21, a) + C(84, 54, 9, l) + C(115, 54, 9, l),
                7 => P("M64 58Q100 78 136 58L128 75H72Z", a) + P("M70 66L61 49 81 59M130 66L139 49 119 59M87 67L100 44 113 67", l),
                8 => P("M58 69L81 52 96 6 115 20 112 51 145 74 100 81Z", b) + P("M80 54L112 58", "none", a, 5),
                9 => P("M72 79V39L100 26 128 39V79Z", b) + P("M75 40L50 23 53 52 70 59M125 40L150 23 147 52 130 59", a) + R(74, 65, 52, 12, l),
                10 => P("M52 65L66 28 97 50 134 26 149 64 99 77Z", b) + Emblem(t, 101, 54, .6),
                11 => P("M66 79L70 34 98 16 130 35 135 79Z", b) + P("M70 40L127 72M78 29L132 60", "none", a, 5),
                12 => P("M58 76L70 43 78 27 122 27 131 44 142 76Z", b) + P("M75 39L68 8 100 29 132 8 125 39", a) + R(64, 68, 72, 9, a),
                13 => P("M67 74L65 43 82 56 88 20 101 47 115 10 121 55 137 39 132 76Z", l) + R(70, 71, 60, 9, a),
                14 => P("M70 78V38Q100 16 130 38V78Z", b) + P("M73 48L50 22 54 45 45 37 52 60 70 66M127 48L150 22 146 45 155 37 148 60 130 66", l),
                _ => P("M64 82L65 38 83 16 115 16 136 41 136 82 118 74 100 79 81 74Z", b) + P("M80 22L100 45 119 22", "none", a, 3),
            };
            if (back) return shape + P("M83 53Q100 42 117 53V78H83Z", b) + Emblem(t, 100, 65, .45);
            return shape + (t.Style is 2 or 9 or 12 or 14 ? P("M80 55H120L116 67H84Z", Ink) + P("M100 56V65", "none", a) : Emblem(t, 100, 53, .42));
        }
        if (slot == "top")
        {
            string torso = (t.Style % 4) switch
            {
                0 => P("M68 92L87 90 100 109 113 90 132 92V190H109L100 177 91 190H68Z", b),
                1 => P("M69 92L87 87 100 99 113 87 131 92 133 194H67Z", b),
                2 => P("M68 99L79 90H121L132 99 126 174 132 190H68L74 174Z", b),
                _ => P("M68 95Q100 85 132 95L127 190H73Z", b),
            };
            string shoulders = (t.Style % 4) is 2 or 3
                ? P("M35 111L43 92 62 89 65 119 39 128ZM135 119L138 89 157 92 165 111 161 128Z", b) + P("M40 114L61 106M139 106L160 114", "none", a, 4)
                : R(40, 97, 24, 65, b, 8) + R(136, 97, 24, 65, b, 8) + R(40, 150, 24, 10, a) + R(136, 150, 24, 10, a);
            string detail = back ? P("M75 98L125 177M125 98L75 177", "none", a, 3)
                : (t.Style % 4) switch
                {
                    0 => P("M77 94L100 120 123 94M100 120V169M70 145H88M112 145H130", "none", a, 3),
                    1 => P("M83 92L95 190M117 92L105 190", "none", a, 4),
                    2 => P("M74 112L100 124 126 112M76 145L100 152 124 145M76 158H124", "none", l, 3),
                    _ => string.Concat(Enumerable.Range(0, 4).Select(y => P($"M76 {110+y*14}l8 8 8-8 8 8 8-8 8 8 8-8", "none", a))),
                };
            return shoulders + torso + detail + R(70, 174, 60, 9, a) + R(94, 171, 12, 15, l) + Emblem(t, 100, back ? 124 : 137, .56);
        }
        if (slot == "bottom")
        {
            string legs = P("M69 198H97V298H69ZM103 198H131V298H103Z", b);
            string skirt = t.Style % 4 == 1 ? P("M69 196H131L134 261 104 253 100 225 96 253 66 261Z", b) + P("M76 199L73 248M124 199L127 248", "none", a, 3) : "";
            string knees = t.Style % 4 >= 2 ? P("M72 226L83 219 94 226 91 245 83 250 75 245ZM106 226L117 219 128 226 125 245 117 250 109 245Z", l) : R(71, 234, 24, 9, a) + R(105, 234, 24, 9, a);
            return legs + knees + skirt + P("M69 268H97V307H67L67 295ZM103 268H131L133 295V307H103Z", back ? b : Ink) + P("M72 275H94M106 275H128M72 288H94M106 288H128", "none", a, 3);
        }
        string shield = (t.Style % 8) switch
        {
            0 => P("M121 140L151 129 181 140 178 193 151 225 124 193Z", b),
            1 => C(151, 176, 34, b),
            2 => P("M122 135H180V189L151 218 122 189Z", b),
            3 => P("M128 132H175L183 144V214H119V144Z", b),
            4 => P("M151 129L184 177 151 225 118 177Z", b),
            5 => P("M166 131A44 44 0 1 0 166 220A34 34 0 0 1 166 131Z", b),
            6 => R(122, 138, 59, 78, b) + P("M133 141V211M176 148H143M176 157H143", "none", a, 3),
            _ => P("M126 135L151 147 176 135 182 160 176 196 151 222 126 196 120 160Z", b),
        };
        return shield + (back ? R(141, 152, 20, 48, "#765A44") + P("M126 150L175 200M175 150L126 200", "none", a, 3)
            : Emblem(t, 151, 174, 1.25) + C(151, 144, 3, l) + C(151, 207, 3, l));
    }

    private static string SideArmor(string slot, Theme t)
        => slot switch
        {
            "hat" => $"<g transform=\"translate(48 2) scale(.55 .98)\">{Armor(slot, t, false)}</g>",
            "shield" => $"<g transform=\"translate(15 0) scale(.58 1)\">{Armor(slot, t, false)}</g>",
            "top" => P("M90 94L108 97 118 111 113 181 107 191H87L90 156Z", t.Base)
                + P("M96 98L101 168M90 177H112M94 113L110 124", "none", t.Trim, 3) + Emblem(t, 103, 140, .48),
            _ => P("M91 198H109L112 270 119 300V307H90V285Z", t.Base)
                + R(90, 270, 24, 36, Ink) + P("M93 236L106 231 109 246 95 253ZM93 280H110", t.Trim),
        };

    private static string Weapon(int style, Theme t)
    {
        string metal = t.Light, trim = t.Trim, wood = t.Base;
        string grip = R(47, 193, 8, 35, wood) + P("M47 201L55 204M47 211L55 214M47 221L55 224", "none", trim) + C(51, 232, 5, trim);
        string blade = style switch
        {
            0 => P("M46 194L44 144Q45 118 68 103Q55 147 58 194Z", metal) + P("M39 192Q70 197 60 218", "none", trim, 5),
            1 => R(48, 143, 6, 111, wood) + P("M63 103A27 27 0 1 0 63 152A22 22 0 0 1 63 103Z", trim) + C(51, 130, 8, metal),
            2 => P("M42 187L42 126 51 103 60 126 60 187 51 197Z", metal) + R(28, 187, 46, 7, trim) + P("M51 116V182", "none", trim),
            3 => R(48, 140, 6, 120, wood) + P("M51 101L67 132 51 163 35 132Z", metal) + P("M51 112V150", "none", trim, 3),
            4 => P("M46 192Q26 167 42 139L51 158 67 126Q77 161 56 194Z", metal) + R(35, 192, 32, 7, trim),
            5 => P("M64 105Q4 179 64 250L50 244Q14 179 50 111Z", wood) + P("M64 105L48 177 64 250", "none", trim) + P("M19 179H88M79 173L90 179 79 185", "none", metal, 3),
            6 => R(48, 139, 7, 101, wood) + P("M20 137Q55 119 88 142L56 138 54 164 42 164 44 139Z", metal) + R(42, 137, 18, 17, trim),
            7 => R(48, 153, 7, 92, wood) + P("M51 111L60 125 74 134 64 144 66 162 51 155 36 162 38 144 28 134 42 125Z", trim) + C(51, 136, 12, metal),
            8 => R(48, 158, 6, 83, wood) + C(51, 135, 24, trim) + C(51, 133, 16, metal) + P("M36 118L64 148M40 145L64 120", "none", wood, 2),
            9 => R(48, 125, 8, 123, wood) + P("M45 118Q14 113 14 143Q19 168 43 158L54 145 74 158 84 132 66 116 57 128Z", metal) + R(44, 129, 18, 18, trim),
            10 => P("M45 191L41 153 48 149 43 140 51 137 48 128 60 107Q65 157 57 191Z", metal) + P("M34 195Q69 183 62 215L53 222", "none", trim, 5),
            11 => R(48, 120, 6, 141, wood) + P("M51 98L59 122 55 149 76 131 87 160 59 166 51 184 43 156 29 144 44 135Z", metal),
            12 => P("M46 193Q45 144 71 104Q59 155 57 194Z", metal) + P("M37 194H66", "none", trim, 6) + P("M52 184Q52 143 66 118", "none", trim),
            13 => R(48, 156, 6, 103, wood) + P("M51 100L65 136 59 169 51 181 43 169 37 136Z", metal) + P("M51 112V165M43 138L51 147 59 138", "none", trim, 3),
            14 => R(48, 151, 7, 97, wood) + R(20, 119, 63, 40, metal, 4) + R(39, 115, 24, 48, trim) + Emblem(t, 51, 137, .55),
            15 => R(48, 123, 7, 137, wood) + P("M48 126Q10 102 9 156Q22 126 48 143L79 151 68 124Z", metal) + P("M51 128L51 154", "none", trim, 5),
            16 => P("M48 194L51 101 56 193Z", metal) + P("M29 195Q51 181 75 195M37 198Q35 220 56 221", "none", trim, 4),
            17 => R(48, 119, 7, 137, wood) + P("M45 130L24 112 14 145 22 170 45 154ZM58 130L79 112 89 145 81 170 58 154Z", metal) + R(43, 131, 17, 22, trim),
            18 => R(47, 128, 9, 103, wood) + P("M15 169Q50 128 88 169L79 173Q52 148 24 173Z", metal) + P("M15 169L51 194 88 169M51 113V185M45 122L51 108 57 122", "none", trim, 3),
            19 => R(48, 143, 7, 115, wood) + P("M26 108L29 142 46 150V111L51 99 57 111V150L74 142 77 108 84 122 80 153 56 164 46 164 22 153 19 122Z", metal),
            20 => R(48, 131, 7, 120, wood) + P("M50 135Q48 109 76 119V134", "none", trim, 5) + R(62, 136, 28, 38, wood) + R(67, 142, 18, 25, metal) + P("M62 134H90M76 142V167", "none", trim, 3),
            21 => R(47, 171, 8, 74, wood) + P("M51 170Q85 120 34 120", "none", trim, 4) + P("M28 103L36 106 45 102 48 113 55 120 44 129 42 141 30 136 18 139 17 127 9 120 19 111 20 101Z", metal),
            22 => P("M45 194L38 174 44 171 35 151 44 155 43 131 51 104 60 136 68 142 59 152 69 169 58 169 57 194Z", metal) + P("M31 194H73M51 126V187", "none", trim, 4),
            23 => P("M65 104L48 99 24 124 29 144 17 168 23 197 30 216 48 249 66 250Q21 176 65 104Z", wood) + P("M65 104L49 179 66 250M20 179H88", "none", trim, 3) + P("M30 133L44 123M24 203L39 216", "none", metal, 5),
            _ => P("M35 184L39 122 51 99 64 122 69 184 51 199Z", metal) + P("M25 189L51 180 79 189 73 200 51 193 31 200Z", trim) + Emblem(t, 51, 151, .6) + P("M51 110V128M51 171V181", "none", wood, 3),
        };
        return blade + grip;
    }

    private static string Trinket(Theme t, bool gem)
    {
        if (gem)
        {
            string shape = (t.Style % 4) switch
            {
                0 => P("M32 5L53 20 49 44 32 59 15 44 11 20Z", t.Base),
                1 => P("M19 8H45L58 27 32 59 6 27Z", t.Base),
                2 => P("M32 4L56 31 32 60 8 31Z", t.Base),
                _ => P("M17 7L45 10 58 33 43 55 18 57 6 32Z", t.Base),
            };
            return shape + P("M19 20L42 19 47 34 32 48 17 34Z", t.Light) + P("M32 6V18M8 29L17 34M56 29L47 34M32 48V58M19 20L32 48 42 19", "none", t.Trim, 2) + C(24, 25, 3, "#FFFFFF", "none");
        }
        string mount = (t.Style % 4) switch
        {
            0 => C(32, 35, 22, t.Trim) + C(32, 35, 14, "none") + P("M21 18L32 7 43 18 32 30Z", t.Light),
            1 => P("M10 7Q10 33 32 39Q54 33 54 7", "none", t.Trim, 4) + P("M32 29L46 43 32 60 18 43Z", t.Light),
            2 => R(10, 19, 44, 30, t.Base, 8) + Emblem(t, 32, 34, .95),
            _ => P("M15 8Q7 22 18 29M49 8Q57 22 46 29", "none", t.Trim, 4) + C(18, 39, 12, t.Light) + C(46, 39, 12, t.Light) + P("M18 29V50M46 29V50", "none", t.Trim, 2),
        };
        return mount;
    }
}
