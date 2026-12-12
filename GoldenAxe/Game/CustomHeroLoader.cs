// Custom hero mod loader for GoldenAxe Path-B customization.
// Loads folder-based custom characters from Assets/GoldenAxe/Heroes/<slug>/
// and LocalAssetDirectory/Heroes/<slug>/ without modifying original arcade assets.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace GoldenAxe;

internal static class CustomHeroLoader
{
    private const int CustomAddressBase = 0x100000;
    private const int CustomAddressStride = 0x1000;

    internal static (HeroDefinition[] Heroes, int[] PaletteIndices) LoadAll(
        string assetDirectory,
        bool includeLocalOverrides,
        List<SpriteFrame> frames,
        Dictionary<int, AnimationStep[]> animations,
        Dictionary<int, int[]> attacks,
        Dictionary<int, int[][]> riders,
        List<int[]> spriteColors,
        ref byte[] spritePens,
        int spriteStride)
    {
        var heroFolders = DiscoverHeroFolders(assetDirectory, includeLocalOverrides);
        if (heroFolders.Count == 0)
            return ([], []);

        var loadedHeroes = new List<HeroDefinition>();
        var loadedPalettes = new List<int>();
        var penRows = new List<byte[]> { spritePens };
        var currentAtlasHeight = spritePens.Length / spriteStride;

        for (var slot = 0; slot < heroFolders.Count; slot++)
        {
            var folder = heroFolders[slot];
            var jsonPath = Path.Combine(folder, "hero.json");
            var sheetPath = Path.Combine(folder, "sheet.png");
            if (!File.Exists(jsonPath) || !File.Exists(sheetPath))
                continue;

            var config = JObject.Parse(File.ReadAllText(jsonPath));
            var (sheetPens, sheetHeight) = ReadPenSheet(sheetPath, spriteStride);
            if (sheetHeight <= 0)
                continue;

            var yOffset = currentAtlasHeight;
            penRows.Add(sheetPens);
            currentAtlasHeight += sheetHeight;

            var frameBaseIndex = frames.Count;
            var rawFrames = (JArray)config["frames"];
            if (rawFrames == null || rawFrames.Count == 0)
                continue;

            foreach (var f in rawFrames)
            {
                frames.Add(new SpriteFrame(
                    (int)f[0],
                    (int)f[1] + yOffset,
                    (int)f[2],
                    (int)f[3],
                    (int)f[4],
                    (int)f[5]));
            }

            // Palette (16 RGB colors from 96-char hex string)
            var paletteHex = (string)config["palette"] ?? new string('0', 96);
            var paletteRgb = Enumerable.Range(0, 16)
                .Select(i => int.Parse(paletteHex.Substring(i * 6, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .ToArray();
            var paletteIndex = spriteColors.Count;
            spriteColors.Add(paletteRgb);
            loadedPalettes.Add(paletteIndex);

            // Synthetic non-colliding animation addresses for this custom hero
            var addrBase = CustomAddressBase + slot * CustomAddressStride;
            var animMap = (JObject)config["animations"];
            var atkMap = (JObject)config["attacks"];
            var nextAddr = addrBase;

            int RegisterAnim(string key, int fallbackAddr)
            {
                if (animMap?[key] is not JArray stepsJson || stepsJson.Count == 0)
                    return fallbackAddr;

                var addr = nextAddr++;
                var steps = stepsJson.Select(s => new AnimationStep(
                    frameBaseIndex + (int)s[0],
                    Math.Max(1, (int)s[1]),
                    (int)s[2],
                    (int)s[3],
                    (int)s[4],
                    s[5].ToObject<int[]>())).ToArray();
                animations[addr] = steps;

                if (atkMap?[key] is JArray atkJson)
                    attacks[addr] = atkJson.ToObject<int[]>();
                return addr;
            }

            var templateKey = ((string)config["template"] ?? "ax").ToLowerInvariant();
            var templateHero = HeroDefinition.All.FirstOrDefault(h => h.MagicKey == templateKey) ?? HeroDefinition.All[0];

            var idle = RegisterAnim("idle", templateHero.Moves.Idle);
            var walk = RegisterAnim("walk", templateHero.Moves.Walk);
            var walkUp = RegisterAnim("walkUp", walk);
            var run = RegisterAnim("run", templateHero.Moves.Run);
            var atk1 = RegisterAnim("atk1", templateHero.Moves.Attacks[0]);
            var atk2 = RegisterAnim("atk2", templateHero.Moves.Attacks[1]);
            var atk3 = RegisterAnim("atk3", templateHero.Moves.Attacks[2]);
            var atk4 = RegisterAnim("atk4", templateHero.Moves.Attacks[3]);
            var hurt = RegisterAnim("hurt", templateHero.Moves.Hurt);
            var fly = RegisterAnim("fly", templateHero.Moves.Fly);
            var getUp = RegisterAnim("getUp", templateHero.Moves.GetUp);
            var jump = RegisterAnim("jump", templateHero.Moves.Jump);
            var jumpAttack = RegisterAnim("jumpAttack", templateHero.Moves.JumpAttack);
            var magic = RegisterAnim("magic", templateHero.Magic);
            var knee = RegisterAnim("knee", templateHero.Knee);
            var throwAnim = RegisterAnim("throw", templateHero.Throw);
            var back = RegisterAnim("back", templateHero.Back);
            var dash = RegisterAnim("dash", templateHero.Dash);
            var plunge = RegisterAnim("plunge", templateHero.Plunge);

            var footMoves = new Moves(idle, walk, walkUp, run, [atk1, atk2, atk3, atk4], hurt, fly, getUp, jump, jumpAttack);

            // Clone template beast animations with custom hero's rider overlay frame
            var riderLocalFrame = (int?)config["riderFrame"] ?? 0;
            var riderGlobalFrame = frameBaseIndex + riderLocalFrame;
            var riderOffset = config["riderOffset"]?.ToObject<int[]>() ?? [4, -12];

            Moves CloneMountedMoves(Moves sourceMoves)
            {
                var cloned = new Dictionary<int, int>();

                int CloneAddr(int srcAddr)
                {
                    if (srcAddr == 0)
                        return 0;
                    if (cloned.TryGetValue(srcAddr, out var existing))
                        return existing;

                    var dstAddr = nextAddr++;
                    cloned[srcAddr] = dstAddr;
                    if (animations.TryGetValue(srcAddr, out var srcSteps))
                    {
                        animations[dstAddr] = srcSteps.ToArray();
                        if (attacks.TryGetValue(srcAddr, out var srcAtk))
                            attacks[dstAddr] = srcAtk.ToArray();

                        if (riders.TryGetValue(srcAddr, out var srcRiders))
                        {
                            riders[dstAddr] = srcRiders.Select(r => new[]
                            {
                                riderGlobalFrame,
                                r[1],
                                r[2] + riderOffset[0],
                                r[3] + riderOffset[1]
                            }).ToArray();
                        }
                        else
                        {
                            riders[dstAddr] = Enumerable.Repeat(
                                new[] { riderGlobalFrame, 0, riderOffset[0], riderOffset[1] },
                                Math.Max(1, srcSteps.Length)).ToArray();
                        }
                    }
                    return dstAddr;
                }

                return new Moves(
                    CloneAddr(sourceMoves.Idle),
                    CloneAddr(sourceMoves.Walk),
                    CloneAddr(sourceMoves.WalkUp),
                    CloneAddr(sourceMoves.Run),
                    sourceMoves.Attacks.Select(CloneAddr).ToArray(),
                    CloneAddr(sourceMoves.Hurt),
                    CloneAddr(sourceMoves.Fly),
                    CloneAddr(sourceMoves.GetUp),
                    CloneAddr(sourceMoves.Jump),
                    CloneAddr(sourceMoves.JumpAttack),
                    CloneAddr(sourceMoves.Dash));
            }

            var mountedChicken = CloneMountedMoves(templateHero.MountedMoves);
            var mountedBlueDragon = CloneMountedMoves(templateHero.DragonMoves);
            var mountedRedDragon = CloneMountedMoves(templateHero.RedDragonMoves);

            // Portrait (16x16 HUD pens + 8-color palette) and optional 52x52 selection-screen portrait
            var portraitPath = Path.Combine(folder, "portrait.png");
            byte[] portraitPens = File.Exists(portraitPath) ? ReadPortraitPens(portraitPath) : null;
            var selectPortraitPath = Path.Combine(folder, "select-portrait.png");
            var selectPortrait = File.Exists(selectPortraitPath) ? ReadSelectPortrait(selectPortraitPath) : null;
            var portraitHex = config["portraitColors"]?.ToObject<string[]>();
            var portraitColors = portraitHex is { Length: >= 8 }
                ? portraitHex.Take(8).Select(h => int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray()
                : templateHero.PortraitColors;
            var syntheticPortraitTile = -(slot + 1);

            var magicKey = ((string)config["magicKey"] ?? templateHero.MagicKey).ToLowerInvariant();
            if (magicKey is not ("ax" or "tyris" or "gilius"))
                magicKey = "ax";

            var thresholds = config["magicThresholds"]?.ToObject<int[]>();
            if (thresholds == null || thresholds.Length == 0)
                thresholds = templateHero.MagicThresholds;

            var selectLocalFrame = (int?)config["selectFrame"] ?? 0;
            var sleepLocalFrame = (int?)config["sleepFrame"] ?? 0;
            var enableSwipes = (bool?)config["weaponSwipes"] ?? false;
            var name = ((string)config["name"] ?? Path.GetFileName(folder)).ToUpperInvariant();

            loadedHeroes.Add(new HeroDefinition(
                name,
                magicKey,
                paletteIndex,
                syntheticPortraitTile,
                portraitColors,
                thresholds,
                footMoves,
                mountedChicken,
                magic,
                knee,
                throwAnim,
                back,
                dash,
                plunge)
            {
                SelectFrameOverride = frameBaseIndex + selectLocalFrame,
                SleepFrameOverride = frameBaseIndex + sleepLocalFrame,
                CustomDragonMoves = mountedBlueDragon,
                CustomRedDragonMoves = mountedRedDragon,
                CustomPortraitPens = portraitPens,
                SelectPortrait = selectPortrait,
                EnableWeaponSwipes = enableSwipes
            });
        }

        if (penRows.Count > 1)
        {
            var totalBytes = penRows.Sum(p => p.Length);
            var combined = new byte[totalBytes];
            var offset = 0;
            foreach (var chunk in penRows)
            {
                Buffer.BlockCopy(chunk, 0, combined, offset, chunk.Length);
                offset += chunk.Length;
            }
            spritePens = combined;
        }

        return (loadedHeroes.ToArray(), loadedPalettes.ToArray());
    }

    private static List<string> DiscoverHeroFolders(string assetDirectory, bool includeLocalOverrides)
    {
        var bySlug = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Scan(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                return;
            foreach (var dir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var slug = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(slug) && File.Exists(Path.Combine(dir, "hero.json")))
                    bySlug[slug] = dir;
            }
        }

        Scan(Path.Combine(assetDirectory, "Heroes"));
        if (includeLocalOverrides)
            Scan(Path.Combine(ArcadeData.LocalAssetDirectory, "Heroes"));

        return bySlug.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Value).ToList();
    }

    private static (byte[] Pens, int Height) ReadPenSheet(string path, int targetStride)
    {
        using var bitmap = SKBitmap.Decode(path);
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return ([], 0);

        var copyWidth = Math.Min(bitmap.Width, targetStride);
        var pens = new byte[targetStride * bitmap.Height];
        var pixels = bitmap.Pixels;
        for (var y = 0; y < bitmap.Height; y++)
        {
            var srcRow = y * bitmap.Width;
            var dstRow = y * targetStride;
            for (var x = 0; x < copyWidth; x++)
            {
                var c = pixels[srcRow + x];
                pens[dstRow + x] = c.Alpha == 0 ? (byte)0 : (byte)Math.Clamp((int)Math.Round(c.Red / 17.0), 0, 15);
            }
        }
        return (pens, bitmap.Height);
    }

    private static byte[] ReadPortraitPens(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        if (bitmap == null || bitmap.Width != 16 || bitmap.Height != 16)
            return null;

        var pixels = bitmap.Pixels;
        var pens = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var c = pixels[i];
            pens[i] = c.Alpha == 0 ? (byte)0 : (byte)Math.Clamp((int)Math.Round(c.Red / 32.0), 0, 7);
        }
        return pens;
    }

    private static (int Width, int Height, int[] RgbPixels)? ReadSelectPortrait(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return null;

        var pixels = bitmap.Pixels;
        var rgb = new int[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            rgb[i] = c.Alpha < 128 ? -1 : (c.Red << 16) | (c.Green << 8) | c.Blue;
        }
        return (bitmap.Width, bitmap.Height, rgb);
    }
}
