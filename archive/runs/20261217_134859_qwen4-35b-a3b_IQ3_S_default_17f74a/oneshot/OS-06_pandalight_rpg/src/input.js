/** Keyboard + mouse input with edge-triggered presses and browser-interference blocking. */

const PREVENT_KEYS = new Set(['Space', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Tab']);

export class Input {
  constructor(target) {
    this.target = target;
    this.keys = new Set();
    this.pressedKeys = new Set();
    this.buttons = [false, false, false];
    this.pressedButtons = new Set();
    this.mouse = { x: 0, y: 0 };       // canvas CSS pixels
    this.enabled = true;
    this._onKeyDown = this._onKeyDown.bind(this);
    this._onKeyUp = this._onKeyUp.bind(this);
    this._onMouseDown = this._onMouseDown.bind(this);
    this._onMouseUp = this._onMouseUp.bind(this);
    this._onMouseMove = this._onMouseMove.bind(this);
    this._onContext = this._onContext.bind(this);
    this._onBlur = this._onBlur.bind(this);
    this._onWheel = this._onWheel.bind(this);
  }

  attach() {
    window.addEventListener('keydown', this._onKeyDown, { passive: false });
    window.addEventListener('keyup', this._onKeyUp);
    window.addEventListener('blur', this._onBlur);
    window.addEventListener('contextmenu', this._onContext);
    this.target.addEventListener('mousedown', this._onMouseDown);
    window.addEventListener('mouseup', this._onMouseUp);
    window.addEventListener('mousemove', this._onMouseMove);
    this.target.addEventListener('wheel', this._onWheel, { passive: false });
  }

  detach() {
    window.removeEventListener('keydown', this._onKeyDown);
    window.removeEventListener('keyup', this._onKeyUp);
    window.removeEventListener('blur', this._onBlur);
    window.removeEventListener('contextmenu', this._onContext);
    this.target.removeEventListener('mousedown', this._onMouseDown);
    window.removeEventListener('mouseup', this._onMouseUp);
    window.removeEventListener('mousemove', this._onMouseMove);
    this.target.removeEventListener('wheel', this._onWheel);
  }

  _typing() {
    const el = document.activeElement;
    return !!el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable);
  }

  _onKeyDown(e) {
    if (this._typing()) return;
    if (PREVENT_KEYS.has(e.code)) e.preventDefault();
    if (!e.repeat) this.pressedKeys.add(e.code);
    this.keys.add(e.code);
  }

  _onKeyUp(e) { this.keys.delete(e.code); }

  _onMouseDown(e) {
    if (e.button >= 0 && e.button <= 2) {
      this.buttons[e.button] = true;
      this.pressedButtons.add(e.button);
      e.preventDefault();
    }
  }

  _onMouseUp(e) { if (e.button >= 0 && e.button <= 2) this.buttons[e.button] = false; }

  _onMouseMove(e) {
    const r = this.target.getBoundingClientRect();
    this.mouse.x = e.clientX - r.left;
    this.mouse.y = e.clientY - r.top;
  }

  _onContext(e) { e.preventDefault(); }
  _onWheel(e) { e.preventDefault(); }
  _onBlur() { this.keys.clear(); this.buttons = [false, false, false]; }

  isDown(code) { return this.enabled && this.keys.has(code); }
  wasPressed(code) { return this.enabled && this.pressedKeys.has(code); }
  buttonDown(i) { return this.enabled && this.buttons[i]; }
  buttonPressed(i) { return this.enabled && this.pressedButtons.has(i); }

  get axis() {
    let x = 0, y = 0;
    if (this.isDown('KeyA') || this.isDown('ArrowLeft')) x -= 1;
    if (this.isDown('KeyD') || this.isDown('ArrowRight')) x += 1;
    if (this.isDown('KeyW') || this.isDown('ArrowUp')) y -= 1;
    if (this.isDown('KeyS') || this.isDown('ArrowDown')) y += 1;
    if (x !== 0 && y !== 0) { const inv = 1 / Math.SQRT2; x *= inv; y *= inv; }
    return { x, y };
  }

  endFrame() { this.pressedKeys.clear(); this.pressedButtons.clear(); }
}