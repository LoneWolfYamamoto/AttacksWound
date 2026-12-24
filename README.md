# Normal Attacks Wound Monsters (AttacksWound) 1.0.0

With the Clutch Claw Boost skill, plain attacks wound monsters: a part is wounded each time you have dealt 3% of the monster's maximum health to it (adjustable from 1% to 10%).

## What it does

- Needs the skill Clutch Claw Boost (Shaver Jewel). Without the skill, nothing changes.
- The damage of your attacks is added up for each part. When it reaches the set share of the monster's maximum health, your next hit wounds that part.
- It is the game's own wound, with the same look, effect and duration as one made with the clutch claw.
- When this mod makes a wound, the game's wound sound is played louder, so you notice it. You can choose Normal, Louder or Loudest.
- While a part is wounded, damage to it is not counted. Counting starts again when the wound closes.

## Requirements

- Monster Hunter: World: Iceborne (PC / Steam), game version 15.23 (build 421810).
- SharpPluginLoader 2.0.0 (https://github.com/Fexty12573/SharpPluginLoader) and the .NET 8 runtime. With another version of SharpPluginLoader some features may switch themselves off.

## Installation

1. Install SharpPluginLoader 2.0.0 first.
2. Extract the zip into the game folder (the folder that contains `MonsterHunterWorld.exe`), so that `nativePC\plugins\CSharp\AttacksWound\AttacksWound.dll` exists.
3. The config file `nativePC\plugins\CSharp\AttacksWound\AttacksWound.json` is created on the first start. Edit it while the game is closed.

## Usage

- Equip Clutch Claw Boost and attack as usual, with any weapon.
- `F5`: opens the settings menu. Most settings below can be changed there while you play.
- The menu shows how much damage is needed for the current monster and how far the last part has come.

## Settings

| Setting | Default | Description |
|---|---|---|
| `Name` | `"AttacksWound"` | Config name used by SharpPluginLoader. Do not change. |
| `Version` | `"1"` | Config format field of SharpPluginLoader, not the mod version. Leave it as it is. |
| `Enabled` | `true` | Switches the mod on or off. |
| `HealthPercent` | `3` | A part is wounded each time it has taken this many percent of the monster's maximum health from you, 1 to 10. |
| `WoundSound` | `"louder"` | Loudness of the wound sound when this mod makes the wound: `"normal"` (as in the game), `"louder"` or `"loudest"`. |
| `Language` | `"en"` | Language of the mod's texts, `"en"` or `"ja"`. Follows the language of the F5 menu. |
| `WriteLog` | `false` | `true` writes a log to `nativePC\plugins\CSharp\AttacksWound\logs\`. `false`: no log file or folder is created. |

## Settings menu (F5)

- Press `F5` in the game to open the settings menu. It is built into this mod, so there is nothing else to download.
- The menu lists all SharpPluginLoader mods you have installed. Most mods by LoneWolfYamamoto can be switched on and off and set up there while you play.
- With several of these mods installed, there is still only one menu.
- The menu starts in English and can be switched to Japanese. The language also applies to the settings screens of the mods. Its key (`MenuKey`), its language and the values you change are kept in `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json`. Mods with a settings screen of their own keep their settings in their own json file.
- A value you changed in the menu is used again at the next start, even if you edit the mod's config file. To change it, use the menu again, or delete `ModMenuSettings.json` while the game is closed.

## Multiplayer

- It works in multiplayer too and gives you an advantage. Only your own damage is counted.
- When another hunter's PC runs the monster (usually in a quest someone else hosts), the wound exists only in your game: only you see it and only your attacks benefit from it.

## Known issues

- Parts that cannot be wounded in the game cannot be wounded with this mod either. Monsters with special wound rules of their own are left out too.

## Uninstallation

Close the game and delete the folder `nativePC\plugins\CSharp\AttacksWound`. When you have removed all mods by LoneWolfYamamoto, you can delete the folder `ModMenuSettings` too.

## Disclaimer

- This is an unofficial mod. It is not affiliated with Capcom or Nexus Mods. Monster Hunter is a trademark of Capcom Co., Ltd.
- The mod reads and writes values in the game's memory while the game runs. Back up your save data and use it at your own risk.
- The software is provided "as is", without warranty of any kind (see `LICENSE`). The author is not responsible for any damage resulting from its use.

## Credits

- SharpPluginLoader by Fexty (MIT License): https://github.com/Fexty12573/SharpPluginLoader

## Building from source

1. Install the .NET 8 SDK.
2. Copy `SharpPluginLoader.Core.dll` from `<game>\nativePC\plugins\CSharp\Loader\` into a folder named `ref` next to `AttacksWound.csproj` (or pass the folder with `-p:SplRefDir=<folder>/`).
3. Run `dotnet build -c Release`. The plugin is written to `bin\Release\net8.0\AttacksWound.dll`.

## License

MIT License, Copyright (c) 2026 LoneWolfYamamoto. See `LICENSE` (`LICENSE.txt` in the zip).

Source: https://github.com/LoneWolfYamamoto/AttacksWound

## 日本語

**攻撃するだけで傷が付く**

スキルのクラッチ攻撃強化を付けていると、攻撃するだけで傷が付きます。同じ部位に、モンスターの最大体力の 3％ のダメージを与えるたびに傷が付きます（1〜10％ で変更可）。

### 概要

- スキルのクラッチ攻撃強化（削撃珠）が必要です。付けていないときは何も変わりません。
- 攻撃のダメージを部位ごとに足していき、モンスターの最大体力の決めた割合に届くと、次の一撃でその部位に傷が付きます。
- 付くのはゲームの傷そのものです。見た目も、肉質の軟化も、続く時間も同じです。
- この MOD で傷が付いたときは、ゲームの傷の音がいつもより大きく鳴ります。大きさは、ふつう・大きめ・もっと大きく、から選べます。
- 傷が付いている間のダメージは数えません。傷がふさがると、また数え始めます。

### 使い方

- クラッチ攻撃強化を付けて、どの武器でもふだんどおり攻撃します。
- `F5`：設定メニューを開きます。下の設定のほとんどを、ゲーム中に変えられます。
- メニューには、いまのモンスターに必要なダメージと、最後に当てた部位がどこまで進んだかが出ます。

### 主な設定

- `HealthPercent`（初期値 `3`）：最大体力の何％ で傷が付くか。1〜10 で決めます。小さいほど早く付きます。
- `WoundSound`（初期値 `"louder"`）：この MOD で傷が付いたときの音の大きさ。`"normal"`（ゲームのまま）、`"louder"`（大きめ）、`"loudest"`（もっと大きく）から選びます。

全設定は上の英語の Settings の表にあります。

### マルチプレイ

- マルチプレイでも動き、有利になります。数えるのは自分のダメージだけです。
- ほかの人が立てたクエストでは、傷は自分のゲームにだけ付くことが多く、見えるのも効くのも自分だけです。

### 注意点

- ゲームで傷の付かない部位には、この MOD でも付きません。傷の仕組みが特別なモンスターにも付きません。

### クレジット

- SharpPluginLoader（Fexty、MIT License）：https://github.com/Fexty12573/SharpPluginLoader

### 必要なもの

- Monster Hunter: World: Iceborne（PC / Steam）ver. 15.23（build 421810）
- SharpPluginLoader 2.0.0（https://github.com/Fexty12573/SharpPluginLoader）と .NET 8 ランタイム。ほかの版では一部の機能が止まることがあります。

### 導入

- SharpPluginLoader 2.0.0 を先に導入します。
- zip をゲームフォルダ（`MonsterHunterWorld.exe` のある場所）に展開し、`nativePC\plugins\CSharp\AttacksWound\AttacksWound.dll` の位置に置かれるようにします。
- 設定ファイル `nativePC\plugins\CSharp\AttacksWound\AttacksWound.json` は初回起動時に作られます。編集はゲームを閉じてから行ってください。

### 設定メニュー（F5）

- ゲーム中に `F5` を押すと、設定メニューが開きます。この MOD に入っているので、ほかに導入するものはありません。
- メニューには、導入している SharpPluginLoader の MOD がすべて並びます。LoneWolfYamamoto の MOD は、ほとんどがゲーム中にオン/オフと設定を変えられます。
- この作者の MOD を複数入れていても、メニューは 1 つだけです。
- 初めは英語で、画面の上で日本語に切り替えられます。各 MOD の設定画面も同じ言語になります。メニューのキー（`MenuKey`）、言語、変えた値は `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json` に残ります。自分の設定画面を持つ MOD の設定は、その MOD の json に残ります。
- メニューで変えた値は、MOD の設定ファイルを書き換えても、次の起動でまた使われます。変えるときはメニューで変え直すか、ゲームを閉じて `ModMenuSettings.json` を削除してください。

### 削除

- ゲームを閉じて `nativePC\plugins\CSharp\AttacksWound` フォルダを削除します。
- この作者の MOD をすべて削除したら、`ModMenuSettings` フォルダも削除できます。

### 注意

- 非公式の MOD です。Capcom および Nexus Mods とは関係ありません。Monster Hunter は株式会社カプコンの商標です。
- ゲームの実行中にメモリ上の値を読み書きします。セーブデータのバックアップを取り、自己責任でお使いください。
- 無保証です。使用によって生じた損害について、作者は責任を負いません。

### ライセンス

- MIT License（Copyright (c) 2026 LoneWolfYamamoto）。ソース：https://github.com/LoneWolfYamamoto/AttacksWound
