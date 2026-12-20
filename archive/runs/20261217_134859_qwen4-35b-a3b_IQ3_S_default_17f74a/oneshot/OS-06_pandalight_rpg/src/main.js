/** Entry point. */
import { Game } from './game.js';

const canvas = document.getElementById('game');

if (!canvas || !canvas.getContext) {
  document.body.innerHTML = '<p style="color:#fff;font-family:monospace;padding:24px">Canvas is not supported in this browser.</p>';
} else {
  const game = new Game(canvas);
  game.boot();
  // Expose for debugging in the console (no gameplay depends on this).
  window.__emberdeep = game;
}