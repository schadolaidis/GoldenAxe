using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SkiaSharp;

namespace GoldenAxe.Tests;

[TestFixture]
public class CustomHeroLoaderTests
{
    private string m_tempAssetsDir;

    [SetUp]
    public void SetUp()
    {
        m_tempAssetsDir = Path.Combine(Path.GetTempPath(), $"goldenaxe-custom-hero-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(m_tempAssetsDir);

        // Symlink original arcade assets so we can add an isolated Heroes/ folder.
        foreach (var file in Directory.GetFiles(ArcadeData.AssetDirectory))
        {
            File.CreateSymbolicLink(Path.Combine(m_tempAssetsDir, Path.GetFileName(file)), file);
        }
    }

    [TearDown]
    public void TearDown()
    {
        if (!string.IsNullOrEmpty(m_tempAssetsDir) && Directory.Exists(m_tempAssetsDir))
            Directory.Delete(m_tempAssetsDir, recursive: true);
    }

    [Test]
    public void CustomHeroLoadsIntoRosterSelectionCombatAndHud()
    {
        CreateSyntheticHeroMod(Path.Combine(m_tempAssetsDir, "Heroes", "cyber-knight"));

        var data0 = new ArcadeData(m_tempAssetsDir, 0);
        var data1 = new ArcadeData(m_tempAssetsDir, 1);

        Assert.That(data0.Heroes.Length, Is.EqualTo(4));
        Assert.That(data0.Heroes[3].Name, Is.EqualTo("CYBER KNIGHT"));
        Assert.That(data0.Heroes[3].CustomPortraitPens, Is.Not.Null);
        Assert.That(data0.Heroes[3].SelectFrameOverride, Is.GreaterThanOrEqualTo(1177));

        // HeroSelection exposes only the custom hero when custom heroes are installed.
        Assert.That(data0.PlayableHeroes.Length, Is.EqualTo(1));
        Assert.That(data0.PlayableHeroes[0].Name, Is.EqualTo("CYBER KNIGHT"));
        var selection = HeroSelection.Load(data0, hero: 0, demo: false);
        Assert.That(selection, Is.Not.Null);
        Assert.That(selection.Hero, Is.EqualTo(0));
        var selectScreen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, selection.Palette);
        selection.Draw(selectScreen, selection.Palette);
        selection.Tick(new GameInput(X: -1));
        Assert.That(selection.Hero, Is.EqualTo(0));

        // Game initializes with custom hero, walks, attacks, renders HUD portrait, and continues to area 1.
        var game = new Game(data0, character: data0.ToHeroIndex(0));
        Assert.That(game.Character.Name, Is.EqualTo("CYBER KNIGHT"));
        var renderer = new ArcadeRenderer(data0);
        var screen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, data0.Palette);

        // Spawn an enemy in range and swing!
        var enemy = game.Add(ActorKind.Heninger, Moves.Heninger, 0x1b, 16, game.Hero.X + 22, game.Hero.Z);
        var initialHp = enemy.Health;
        game.Tick(new GameInput(Attack: true));
        for (var i = 0; i < 12; i++)
            game.Tick(default);

        Assert.That(enemy.Health, Is.LessThan(initialHp), "Custom hero attack should damage enemy.");
        Assert.DoesNotThrow(() => renderer.Draw(screen, game));

        // Area continuation preserves custom hero index.
        var continued = game.ContinueIn(data1);
        Assert.That(continued.Character.Name, Is.EqualTo("CYBER KNIGHT"));
    }

    [Test]
    public void CustomThreeHeroRosterReplacesBuiltInHeroesOnTitleAndSelection()
    {
        var data = new ArcadeData(ArcadeData.AssetDirectory, 0);
        Assert.That(data.HasCustomRoster, Is.True);
        Assert.That(data.PlayableHeroes.Select(h => h.Name).ToArray(),
            Is.EqualTo(new[] { "FISTO", "PFEILCHEN", "RAX3L" }));

        var intro = ArcadeTitleCard.Load("intro.png", data.Palette.Length);
        var title = ArcadeTitleCard.Load("title.png", data.Palette.Length);
        Assert.That(intro, Is.Not.Null);
        Assert.That(title, Is.Not.Null);

        var introScreen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, intro.Palette);
        intro.Draw(introScreen, intro.Palette, 1.0);

        var titleScreen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, title.Palette);
        title.Draw(titleScreen, title.Palette, 1.0);

        // Render 3-hero Selection Screen with Pfeilchen (center hero, index 1) in front between Fisto and rax3L
        var selection = HeroSelection.Load(data, hero: 1, demo: false);
        Assert.That(selection, Is.Not.Null);
        var selectScreen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, selection.Palette);
        selection.Draw(selectScreen, selection.Palette);

        var outDir = Environment.GetEnvironmentVariable("GOLDENAXE_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            SaveScaledBgra(introScreen, Path.Combine(outDir, "game_intro.png"), scale: 3);
            SaveScaledBgra(titleScreen, Path.Combine(outDir, "game_title.png"), scale: 3);
            SaveScaledBgra(selectScreen, Path.Combine(outDir, "game_select_3heroes.png"), scale: 3);
        }
    }

    [TestCase("FISTO", 0)]
    [TestCase("PFEILCHEN", 1)]
    [TestCase("RAX3L", 2)]
    public void BundledCustomHeroLoadsAndFightsCleanly(string heroName, int playableIndex)
    {
        var data = new ArcadeData(ArcadeData.AssetDirectory, 0);
        Assert.That(data.PlayableHeroes[playableIndex].Name, Is.EqualTo(heroName));
        Assert.That(data.PlayableHeroes[playableIndex].SelectPortrait, Is.Not.Null);

        var game = new Game(data, character: data.ToHeroIndex(playableIndex));
        Assert.That(game.Character.Name, Is.EqualTo(heroName));
        game.Add(ActorKind.Heninger, Moves.Heninger, 0x1b, 16, game.Hero.X + 24, game.Hero.Z);
        game.Tick(new GameInput(Attack: true));
        for (var i = 0; i < 8; i++)
            game.Tick(default);
        var stageScreen = new PixelScreenData(ArcadeData.Width, ArcadeData.Height, data.Palette);
        Assert.DoesNotThrow(() => new ArcadeRenderer(data).Draw(stageScreen, game));
    }

    private static void SaveScaledBgra(PixelScreenData screen, string path, int scale)
    {
        var bgra = new int[screen.Width * screen.Height];
        screen.CopyToBgra(bgra);
        using var bmp = new SKBitmap(screen.Width * scale, screen.Height * scale, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (var y = 0; y < screen.Height; y++)
        for (var x = 0; x < screen.Width; x++)
        {
            var p = bgra[y * screen.Width + x];
            var c = new SKColor((byte)(p >> 16), (byte)(p >> 8), (byte)p, 255);
            for (var dy = 0; dy < scale; dy++)
            for (var dx = 0; dx < scale; dx++)
                bmp.SetPixel(x * scale + dx, y * scale + dy, c);
        }
        using var fs = File.Create(path);
        bmp.Encode(fs, SKEncodedImageFormat.Png, 100);
    }

    private static void CreateSyntheticHeroMod(string heroDir)
    {
        Directory.CreateDirectory(heroDir);

        // 2048x64 pen atlas with a single 32x56 block filled with pen 2 (R=34) and pen 14 (R=238) outline.
        using (var sheet = new SKBitmap(2048, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul))
        {
            sheet.Erase(SKColors.Transparent);
            for (var y = 0; y < 56; y++)
            for (var x = 0; x < 32; x++)
            {
                var border = x == 0 || x == 31 || y == 0 || y == 55;
                byte v = border ? (byte)(14 * 17) : (byte)(2 * 17);
                sheet.SetPixel(x, y, new SKColor(v, v, v, 255));
            }
            using var fs = File.Create(Path.Combine(heroDir, "sheet.png"));
            sheet.Encode(fs, SKEncodedImageFormat.Png, 100);
        }

        // 16x16 HUD portrait (pen 2 -> R=64).
        using (var portrait = new SKBitmap(16, 16, SKColorType.Rgba8888, SKAlphaType.Unpremul))
        {
            portrait.Erase(new SKColor(64, 64, 64, 255));
            using var fs = File.Create(Path.Combine(heroDir, "portrait.png"));
            portrait.Encode(fs, SKEncodedImageFormat.Png, 100);
        }

        // Palette: 0=000000, 1=ffffff, 2=00d8ff, ..., 14=000000, 15=000000
        var palette = "000000" + "ffffff" + "00d8ff" + string.Concat(Enumerable.Repeat("8080ff", 11)) + "000000" + "000000";
        var step = "[0, 4, 0, 0, 0, [-8, 10, -50, 0]]";
        var json = $$"""
        {
          "schemaVersion": 1,
          "slug": "cyber-knight",
          "name": "CYBER KNIGHT",
          "magicKey": "ax",
          "template": "ax",
          "magicThresholds": [1, 3, 5, 6],
          "weaponSwipes": false,
          "palette": "{{palette}}",
          "portraitColors": ["000000", "ffffff", "00d8ff", "0088cc", "004488", "222244", "ffcc00", "ff4400"],
          "selectFrame": 0,
          "sleepFrame": 0,
          "riderFrame": 0,
          "riderOffset": [4, -12],
          "frames": [[0, 0, 32, 56, -16, -56]],
          "animations": {
            "idle": [{{step}}],
            "walk": [{{step}}],
            "walkUp": [{{step}}],
            "run": [{{step}}],
            "atk1": [{{step}}, {{step}}, {{step}}],
            "atk2": [{{step}}, {{step}}, {{step}}],
            "atk3": [{{step}}, {{step}}, {{step}}],
            "atk4": [{{step}}, {{step}}, {{step}}],
            "hurt": [{{step}}],
            "fly": [{{step}}],
            "getUp": [{{step}}, {{step}}],
            "jump": [{{step}}],
            "jumpAttack": [{{step}}, {{step}}],
            "magic": [{{step}}],
            "knee": [{{step}}, {{step}}],
            "throw": [{{step}}, {{step}}],
            "back": [{{step}}, {{step}}],
            "dash": [{{step}}],
            "plunge": [{{step}}]
          },
          "attacks": {
            "atk1": [1, 2, 1, 0, 36, -56, 0],
            "atk2": [1, 2, 1, 0, 36, -56, 0],
            "atk3": [5, 3, 1, 0, 36, -56, 0],
            "atk4": [5, 4, 1, 0, 36, -56, 0],
            "jumpAttack": [5, 3, 1, 0, 36, -56, 0],
            "knee": [1, 2, 1, 0, 26, -56, 0],
            "throw": [5, 4, 1, 0, 30, -56, 0],
            "back": [5, 3, 1, 0, 36, -56, 0],
            "dash": [5, 3, 0, 0, 36, -56, 0],
            "plunge": [5, 4, 0, 0, 36, -56, 0]
          }
        }
        """;
        File.WriteAllText(Path.Combine(heroDir, "hero.json"), json);
    }
}
