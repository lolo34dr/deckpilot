<p align="center">
  <img src="deckpilotbanner.png#gh-light-mode-only" alt="DeckPilot banner" width="760">
  <img src="deckpilotlogo.png#gh-dark-mode-only" alt="DeckPilot logo" width="112">
</p>

<h1 align="center">DeckPilot</h1>

<p align="center">
  A Windows companion to my DIY macropad.<br>
  I made it to turn twelve physical keys into actions I can change whenever I need.
</p>

<p align="center">
  <a href="https://github.com/lolo34dr/deckpilot/releases/latest">Download the latest release</a>
  &nbsp;·&nbsp;
  <a href="#quick-start">Quick start</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/lolo34dr/deckpilot/issues">Issues and ideas</a>
</p>

<p align="center">
  <a href="https://github.com/lolo34dr/deckpilot/releases/latest"><img src="https://img.shields.io/github/v/release/lolo34dr/deckpilot?style=flat-square&amp;color=78b7a0" alt="Latest release"></a>
  <a href="https://github.com/lolo34dr/deckpilot/actions/workflows/windows.yml"><img src="https://github.com/lolo34dr/deckpilot/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows build status"></a>
  <a href="https://github.com/lolo34dr/deckpilot/blob/main/LICENSE"><img src="https://img.shields.io/github/license/lolo34dr/deckpilot?style=flat-square" alt="MIT license"></a>
</p>

<p align="center">
  <a href="README.md">🇬🇧 English</a> ·
  <a href="docs/i18n/README.fr.md">🇫🇷 Français</a>
</p>

[Releases](https://github.com/lolo34dr/deckpilot/releases)

---

## Why I made it

I wanted to configure a small DIY macropad in Windows without hard-coding each key to one application. DeckPilot lets me choose what a key does, keep different layouts in profiles, and change them from the macropad itself.

It works with compatible Arduino Leonardo or Pro Micro boards that send **F13–F24**. Firmware **1.2.0** supports up to two macropads, each with its own profile. The Windows interface is currently in French.

## Quick start

1. Download and run **[DeckPilot-Setup.exe](https://github.com/lolo34dr/deckpilot/releases/latest/download/DeckPilot-Setup.exe)**. The .NET runtime is included.
2. Connect the macropad, start DeckPilot and open **Macropads**. Each connected device has its own card on this page.
3. Click a key on the card you want to configure, then choose an action from the library beside it. With two devices, choose a key on either card; their profiles stay separate. If the on-screen key order does not match the physical buttons, use **Calibrer les touches**.
4. With firmware 1.2.0, the first assigned action enables DeckPilot mode for that device. Unassigned keys stop sending F13–F24 until you switch back to keyboard mode.

## One page for macropads and actions

In **Macropads**, I can see each connected device, its profile and all twelve keys. I select a key and assign its action from the library on the same page. Settings for a device stay with its card, and the layout stacks on narrow windows.

The screenshots below were captured from the **2.4.9 beta**, before this page was consolidated for 2.4.10. I have kept them as historical examples; the current interface looks different.

<details>
<summary>Historical screenshots from the 2.4.9 beta</summary>

![Previous DeckPilot layout with one macropad](docs/media/macropad-one.png)

![Previous DeckPilot layout with two macropads](docs/media/macropad-two.png)
</details>

## Release notes in the app

Since **2.4.10**, the release notes are included in DeckPilot. They appear the first time the updated app opens and can be reopened with **Nouveautés**. The full release history and downloads remain on [GitHub Releases](https://github.com/lolo34dr/deckpilot/releases).

## Optional extras

The app also has a soundboard and microphone filter, plus **DeckPilot Atelier** for flashing and checking boards. They are optional parts of the project, so I keep their instructions separate:

- [Soundboard and microphone guide](docs/SOUNDBOARD.md)
- [Guide utilisateur en français](docs/USER_GUIDE.fr.md)
- [Atelier workshop guide](docs/FACTORY.md)
- [Firmware wiring, compatibility and recovery](firmware/README.md)
- [User guide](docs/USER_GUIDE.md)
- [Roadmap](ROADMAP.md)
- [Release history](CHANGELOG.md)
- [Contributing and issue reports](CONTRIBUTING.md)

## A couple of things to know

Setup needs administrator approval to install under **Program Files**. The published installers are unsigned, so Windows SmartScreen may show a warning. Setup also checks for the signed third-party VB-CABLE driver and installs it if it is missing; this needs an internet connection and administrator approval. VB-CABLE is only needed for soundboard mixing.

While DeckPilot is running, it listens for F13–F24 globally in the current Windows session so macropad actions work while another app is active. Physical F13–F24 keys on that PC use the same configuration.

The project is under the [MIT License](LICENSE). The French overview is maintained by hand. The issue list is the place to report a reproducible problem or suggest what I should improve next.
