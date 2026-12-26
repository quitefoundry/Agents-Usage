---
name: agents-make-game
description: >
  Build a playable single-file HTML5 / Canvas / Three.js browser game saved in %USERPROFILE%\Games\vibes\<slug>\index.html and open it in the default Windows browser. Triggers: make a game, new game, browser game, three.js game, HTML game, arcade game.
---

# Making a Single-File Browser Game

1. Ask what kind of game the user wants (arcade, puzzle, runner, 3D toy, card/board game) if not already specified.
2. Settle before coding:
   - **Goal**, **Controls** (Arrow keys + WASD + Space, plus mouse where natural), **Losing/Winning condition**, **Score**, and **Escalation**.
3. Create `%USERPROFILE%\Games\vibes\<slug>\index.html` as a self-contained HTML5 file (using HTML5 Canvas 2D or Three.js CDN `<script type="importmap">` / ES module) with:
   - Title screen, `Esc`/`P` pause menu, Game Over & instant restart (`R`/`Space`), Web Audio synthesized SFX, `localStorage` best score, fixed-timestep loop, and crisp responsive sizing.
4. Polish game feel: particle bursts, subtle camera shake on hits, smooth easing, readable HUD, and high-contrast dark theme colors.
5. Open `%USERPROFILE%\Games\vibes\<slug>\index.html` in the default browser via `Start-Process` when ready so the user can play immediately.
