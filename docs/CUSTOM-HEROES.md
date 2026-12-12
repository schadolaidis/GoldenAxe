# Custom Heroes (Path-B Mod Loader & Nano Banana Pro Pipeline)

Add any number of custom playable heroes to Golden Axe without modifying the original `sprites-0.png`, `sprites.json.br`, or `tiles.png` files.

## Quickstart

### 1. Clone with submodules & build

```bash
git clone --recursive -b feat/custom-hero-loader https://github.com/schadolaidis/GoldenAxe.git
cd GoldenAxe
dotnet test GoldenAxe.sln
dotnet run --project GoldenAxe/GoldenAxe.csproj
```

### 2. Generate a 5×4 sprite sheet with Nano Banana Pro

Use **`4:3` aspect ratio** (2K or 4K) and replace `[CHARACTER DESCRIPTION]` below:

```text
A strict 5 columns by 4 rows (20 poses total) 2D retro arcade beat-em-up character sprite sheet in the authentic 1989 SEGA System 16B Golden Axe pixel art style. Solid flat pure magenta (#FF00FF) background everywhere. NO grid lines, NO borders, NO frames, NO text, NO numbers, NO labels, NO ground shadows. Every single sprite is cleanly separated with generous magenta padding around it, consistent heroic proportions (~1:1 scale across all poses), crisp hard-edged 16-bit pixel art, limited 12-color vibrant arcade palette with bold cel-like pixel shading and a clean 1-pixel pure black (#000000) outer silhouette outline, zero anti-aliasing, zero blur, zero gradients. Every full-body sprite faces strictly RIGHT in classic 3/4 side-scroller perspective.

Character design: [CHARACTER DESCRIPTION — avoid pure magenta on the outfit, or switch background to #00FF00 neon green]. Identical outfit, armor, weapon, and colors in every single pose.

Exact 5x4 layout (left to right, top to bottom):
Row 1 (Idle & Walk):
(1,1) Heroic idle battle stance holding weapon ready.
(1,2) Walk frame 1: left leg stepping forward, weapon held steady.
(1,3) Walk frame 2: passing stride mid-step.
(1,4) Walk frame 3: right leg stepping forward.
(1,5) Walk frame 4: passing stride returning.

Row 2 (Run & Jump):
(2,1) Sprint run frame 1: leaning forward aggressively, left knee high.
(2,2) Sprint run frame 2: stretched airborne sprint stride.
(2,3) Sprint run frame 3: leaning forward, right knee high.
(2,4) Jump: dynamic mid-air tucked leap, weapon raised high.
(2,5) Jump attack: aerial downward plunging weapon strike.

Row 3 (Combat & Magic):
(3,1) Attack wind-up: torso coiled back, weapon drawn back behind shoulder.
(3,2) Fast horizontal slash: weapon extended straight forward mid-swing.
(3,3) Heavy finisher cleave: wide dramatic overhead-to-forward power slash at maximum reach.
(3,4) Close-range knee strike / grapple throw shove forward.
(3,5) Magic cast: heroic dramatic pose raising weapon straight skyward summoning energy.

Row 4 (Damage, Camp, Mount & Portrait):
(4,1) Hurt recoil: reeling backward in pain from a hit.
(4,2) Knockdown airborne: launched horizontally backward through the air.
(4,3) Lying flat on back on the ground (defeated / sleeping at camp).
(4,4) Riding mount pose: hero seated upright straddling forward as if on a dragon saddle, holding weapon ready.
(4,5) Close-up square arcade HUD face portrait (head and shoulders only, heroic 3/4 front view).
```

### 3. Convert the sprite sheet into a Hero Mod folder

Requires Python 3.9+ and `Pillow` (`pip install pillow`):

```bash
python3 tools/nano_to_goldenaxe.py path/to/sheet.png \
  --slug my-hero \
  --name "MY HERO" \
  --magic ax \
  --out GoldenAxe/Assets/GoldenAxe/Heroes/my-hero
```

- Check `GoldenAxe/Assets/GoldenAxe/Heroes/my-hero/preview.png` to inspect all 20 converted frames and the 16×16 HUD portrait.
- Run `dotnet run --project GoldenAxe/GoldenAxe.csproj` — your character automatically appears in the Hero Select carousel!
- You can also place hero folders in the user override folder (`LocalAssetDirectory/Heroes/<slug>/`).

## Hero Mod Folder Structure

```text
GoldenAxe/Assets/GoldenAxe/Heroes/<slug>/
  hero.json     # Name, magicKey (ax|tyris|gilius), thresholds, 16-color palette, frames, animations, hitboxes
  sheet.png     # 2048px-wide 4-bit pen atlas (Alpha=0 transparent, R=pen*17 for pens 1..14; pen 14=#000000 soft outline)
  portrait.png  # 16x16 3-bit pen HUD portrait (R=pen*32 for pens 1..7)
```
