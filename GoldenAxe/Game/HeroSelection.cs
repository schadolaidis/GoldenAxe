// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// for any purpose. The software is provided as is, without warranty of any kind.

using System;
using System.Linq;
using DTC.Core;

namespace GoldenAxe;

/// <summary>Turns the three arcade figures on the skull's outstretched hand.</summary>
internal sealed class HeroSelection
{
    private const int ConfirmHoldTicks = 45;
    private const int FadeTicks = 18;
    private readonly ArcadeTitleCard m_skull;
    private readonly ArcadeData m_data;
    private readonly byte[][] m_pens;
    private readonly (int Width, int Height, short[] Pixels)?[] m_selectPortraits;
    private readonly byte[][] m_hudPortraitPens;
    private readonly byte m_textGold, m_textCyan, m_textBlack;
    private readonly bool m_demo;
    private readonly int m_count;
    private int m_target, m_previousDirection, m_age;
    private double m_position;
    private readonly Action<ArcadeSound, float> m_playSound;
    private int m_confirmTicks, m_fadeTicks;

    internal float Brightness => 1f - m_fadeTicks / (float)FadeTicks;
    internal int Hero => (m_target % m_count + m_count) % m_count;
    internal Rgb[] Palette => m_skull.Palette;

    internal static HeroSelection Load(ArcadeData data, int hero, bool demo, Action<ArcadeSound, float> playSound = null)
    {
        var skull = ArcadeTitleCard.Load("select.png", 256);
        return skull == null ? null : new HeroSelection(data, skull, Math.Clamp(hero, 0, data.PlayableHeroes.Length - 1), demo, playSound);
    }

    private HeroSelection(ArcadeData data, ArcadeTitleCard skull, int hero, bool demo, Action<ArcadeSound, float> playSound)
    {
        m_data = data;
        m_count = data.PlayableHeroes.Length;
        m_playSound = playSound;
        m_skull = skull;
        m_demo = demo;
        m_target = demo ? (hero + 1) % m_count : hero;
        m_position = m_target;
        int count = skull.Pixels.Max() + 1;
        byte Pen(Rgb color)
        {
            int index = Array.IndexOf(Palette, color, 0, count);
            if (index >= 0)
                return (byte)index;
            if (count < Palette.Length)
            {
                Palette[count] = color;
                return (byte)count++;
            }
            // Fallback to nearest palette entry if custom select.png uses almost all 256 colors.
            var best = 0;
            var bestDist = int.MaxValue;
            for (var i = 0; i < Palette.Length; i++)
            {
                var dr = color.R - Palette[i].R;
                var dg = color.G - Palette[i].G;
                var db = color.B - Palette[i].B;
                var d = dr * dr * 2 + dg * dg * 3 + db * db;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return (byte)best;
        }
        m_textBlack = Pen(Rgb.Black);
        m_textGold = Pen(new Rgb(255, 212, 64));
        m_textCyan = Pen(new Rgb(92, 218, 255));
        m_pens = data.PlayableHeroes.Select(h => data.SpriteColors[h.Palette]
            .Select(c => Pen(new Rgb((byte)(c >> 16), (byte)(c >> 8), (byte)c))).ToArray()).ToArray();
        m_hudPortraitPens = data.PlayableHeroes.Select(h => h.PortraitColors
            .Select(c => Pen(new Rgb((byte)(c >> 16), (byte)(c >> 8), (byte)c))).ToArray()).ToArray();
        m_selectPortraits = data.PlayableHeroes.Select(h =>
        {
            if (h.SelectPortrait is not { } p)
                return ((int Width, int Height, short[] Pixels)?)null;
            var mapped = new short[p.RgbPixels.Length];
            for (var i = 0; i < mapped.Length; i++)
            {
                var rgb = p.RgbPixels[i];
                mapped[i] = rgb < 0 ? (short)-1 : Pen(new Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
            return (p.Width, p.Height, mapped);
        }).ToArray();
    }

    internal bool Tick(GameInput input)
    {
        m_age++;
        if (m_confirmTicks == 0)
        {
            // The demo turns the carousel once to bring its chosen hero to the front.
            var direction = m_demo && m_age == 36 ? 1 : input.X;
            if (direction != 0 && direction != m_previousDirection)
                m_target -= direction;
            m_previousDirection = direction;
            if (input.AdvanceDialogue || m_demo && m_age >= 146)
            {
                // The set-6 sound latch receives these commands on consecutive frames.
                m_playSound?.Invoke(Hero == 0 ? ArcadeSound.SpellCharge : ArcadeSound.FireballImpact, 0.5f);
                m_confirmTicks = 1;
            }
        }
        else
        {
            if (m_confirmTicks == 1)
                m_playSound?.Invoke(Hero == 0 ? ArcadeSound.FireballImpact : ArcadeSound.SpellCharge, 0.5f);
            m_confirmTicks++;
        }
        // One step turn takes about sixty set-6 video ticks.
        m_position += Math.Clamp(m_target - m_position, -1.0 / 60, 1.0 / 60);
        if (Math.Abs(m_target - m_position) < 1e-7)
            m_position = m_target;
        if (m_confirmTicks > ConfirmHoldTicks + 1 && m_position == m_target && m_fadeTicks < FadeTicks)
            m_fadeTicks++;
        return m_fadeTicks == FadeTicks;
    }

    internal void Draw(PixelScreenData screen, Rgb[] palette)
    {
        m_skull.Draw(screen, palette, Brightness);
        var figures = new (double Depth, int Hero, double X)[m_count];
        for (int i = 0; i < figures.Length; i++)
        {
            double angle = (i - m_position) * Math.Tau / m_count;
            // Orbit centered on the carved runic stone pedestal.
            figures[i] = (Math.Cos(angle), i, 102 + 40 * Math.Sin(angle));
        }
        Array.Sort(figures);
        foreach (var (depth, hero, x) in figures)
        {
            var def = m_data.PlayableHeroes[hero];
            var isCustom = def.SelectFrameOverride.HasValue;
            var frameIndex = def.SelectFrameOverride ?? (450 + hero);
            var frame = m_data.Frames[frameIndex];
            double scale = 0.80 + 0.20 * depth;
            int width = Math.Max(1, (int)Math.Round(frame.Width * scale));
            int height = Math.Max(1, (int)Math.Round(frame.Height * scale));
            int left = isCustom
                ? (int)Math.Round(x + frame.Ox * scale)
                : (int)Math.Round(x - (frame.Ox + frame.Width) * scale);
            int top = (int)Math.Round(182 + 16 * depth + frame.Oy * scale);
            // Fully opaque at the front of the orbit, 45% opaque at the back.
            double distance = (1 - depth) / 2;
            byte opacity = (byte)Math.Round(255 * (1 - 0.55 * distance));
            screen.BeginTranslucentSprite(opacity);
            for (int row = 0; row < height; row++)
            {
                int rowStart = (frame.Y + row * frame.Height / height) * m_data.SpriteStride + frame.X;
                for (int col = 0; col < width; col++)
                {
                    int sx = isCustom
                        ? col * frame.Width / width
                        : frame.Width - 1 - col * frame.Width / width;
                    byte pen = m_data.SpritePens[rowStart + sx];
                    if (pen is > 0 and < 15)
                        screen.SetPixel(left + col, top + row, m_pens[hero][pen]);
                }
            }
            screen.EndTranslucentSprite();
        }
        DrawHeroPlaque(screen, Hero);
    }

    private void DrawHeroPlaque(PixelScreenData screen, int heroIndex)
    {
        const int frameCenterX = 259;
        const int portraitTop = 76;
        var hero = m_data.PlayableHeroes[heroIndex];

        if (m_selectPortraits[heroIndex] is { } sp)
        {
            var left = frameCenterX - sp.Width / 2;
            for (var y = 0; y < sp.Height; y++)
            for (var x = 0; x < sp.Width; x++)
            {
                var pen = sp.Pixels[y * sp.Width + x];
                if (pen >= 0)
                    screen.SetPixel(left + x, portraitTop + y, (byte)pen);
            }
        }
        else
        {
            // Render built-in 16x16 hero portrait scaled 3x (48x48) inside the golden frame.
            const int scale = 3;
            const int left = frameCenterX - 16 * scale / 2;
            const int top = portraitTop + 2;
            var pal = m_hudPortraitPens[heroIndex];
            for (var y = 0; y < 16; y++)
            for (var x = 0; x < 16; x++)
            {
                byte pen;
                if (hero.CustomPortraitPens is { Length: 256 } cp)
                    pen = cp[y * 16 + x];
                else
                {
                    var tile = hero.PortraitTile + y / 8 * 2 + x / 8;
                    pen = TilePen(tile, x % 8, y % 8);
                }
                if (pen == 0 || pen >= pal.Length)
                    continue;
                for (var dy = 0; dy < scale; dy++)
                for (var dx = 0; dx < scale; dx++)
                    screen.SetPixel(left + x * scale + dx, top + y * scale + dy, pal[pen]);
            }
        }

        // Display hero name (use tight 7px kerning for 8-10 char names like PFEILCHEN so they fit cleanly).
        var displayName = hero.Name.Length <= 10 ? hero.Name : hero.Name.Split(' ')[0];
        if (displayName.Length > 10)
            displayName = displayName[..10];
        var step = displayName.Length <= 7 ? 8 : 7;
        var textWidth = (displayName.Length - 1) * step + 8;
        DrawText(screen, displayName, frameCenterX - textWidth / 2, 134, m_textGold, step);

        var magicText = $"MAG {hero.MagicLevels}";
        DrawText(screen, magicText, frameCenterX - magicText.Length * 4, 145, m_textCyan);
    }

    private void DrawText(PixelScreenData screen, string text, int left, int top, byte color, int step = 8)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var code = char.ToUpperInvariant(text[i]);
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                var pen = TilePen(code, x, y);
                if (pen != 0)
                    screen.SetPixel(left + i * step + x, top + y, pen == 2 ? m_textBlack : color);
            }
        }
    }

    private byte TilePen(int tile, int x, int y) =>
        m_data.TilePens[(tile / 128 * 8 + y) * m_data.TileStride + tile % 128 * 8 + x];
}
