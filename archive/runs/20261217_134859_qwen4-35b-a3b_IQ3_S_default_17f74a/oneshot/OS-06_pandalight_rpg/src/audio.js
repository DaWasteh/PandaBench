/** Tiny WebAudio synth. No external audio files. */

export class AudioKit {
  constructor() {
    this.ctx = null;
    this.master = null;
    this.muted = false;
    this.noiseBuf = null;
  }

  ensure() {
    if (this.ctx) return this.ctx;
    const AC = (typeof window !== 'undefined') && (window.AudioContext || window.webkitAudioContext);
    if (!AC) return null;
    try {
      this.ctx = new AC();
      this.master = this.ctx.createGain();
      this.master.gain.value = 0.3;
      this.master.connect(this.ctx.destination);
      const len = this.ctx.sampleRate * 0.6;
      this.noiseBuf = this.ctx.createBuffer(1, len, this.ctx.sampleRate);
      const data = this.noiseBuf.getChannelData(0);
      for (let i = 0; i < len; i++) data[i] = Math.random() * 2 - 1;
    } catch (e) { this.ctx = null; }
    return this.ctx;
  }

  resume() { const c = this.ensure(); if (c && c.state === 'suspended') c.resume(); }

  tone(opts) {
    if (this.muted) return;
    const c = this.ensure();
    if (!c) return;
    const t = c.currentTime + (opts.delay || 0);
    const o = c.createOscillator();
    const g = c.createGain();
    o.type = opts.type || 'sine';
    o.frequency.setValueAtTime(opts.freq, t);
    if (opts.to) o.frequency.exponentialRampToValueAtTime(Math.max(20, opts.to), t + opts.dur);
    g.gain.setValueAtTime(0.0001, t);
    g.gain.exponentialRampToValueAtTime(opts.gain || 0.2, t + 0.012);
    g.gain.exponentialRampToValueAtTime(0.0001, t + opts.dur);
    o.connect(g); g.connect(this.master);
    o.start(t); o.stop(t + opts.dur + 0.05);
  }

  noise(opts) {
    if (this.muted) return;
    const c = this.ensure();
    if (!c || !this.noiseBuf) return;
    const t = c.currentTime + (opts.delay || 0);
    const src = c.createBufferSource();
    src.buffer = this.noiseBuf;
    const filt = c.createBiquadFilter();
    filt.type = opts.filter || 'bandpass';
    filt.frequency.setValueAtTime(opts.freq || 900, t);
    if (opts.to) filt.frequency.exponentialRampToValueAtTime(Math.max(60, opts.to), t + opts.dur);
    filt.Q.value = opts.q || 1.2;
    const g = c.createGain();
    g.gain.setValueAtTime(opts.gain || 0.18, t);
    g.gain.exponentialRampToValueAtTime(0.0001, t + opts.dur);
    src.connect(filt); filt.connect(g); g.connect(this.master);
    src.start(t); src.stop(t + opts.dur + 0.05);
  }

  play(name) {
    if (this.muted) return;
    switch (name) {
      case 'swing': this.noise({ freq: 1600, to: 400, dur: 0.16, gain: 0.13, q: 0.8 }); break;
      case 'hit': this.noise({ freq: 800, to: 220, dur: 0.12, gain: 0.16 }); this.tone({ freq: 220, to: 90, dur: 0.1, type: 'square', gain: 0.07 }); break;
      case 'crit': this.tone({ freq: 660, to: 180, dur: 0.16, type: 'square', gain: 0.12 }); this.noise({ freq: 1400, to: 300, dur: 0.14, gain: 0.14 }); break;
      case 'cast': this.tone({ freq: 320, to: 900, dur: 0.2, type: 'sine', gain: 0.11 }); this.noise({ freq: 2200, to: 700, dur: 0.18, gain: 0.07 }); break;
      case 'dash': this.noise({ freq: 500, to: 1800, dur: 0.18, gain: 0.1 }); break;
      case 'hurt': this.tone({ freq: 240, to: 70, dur: 0.28, type: 'sawtooth', gain: 0.14 }); break;
      case 'kill': this.noise({ freq: 500, to: 120, dur: 0.28, gain: 0.14 }); break;
      case 'bossDown': this.tone({ freq: 120, to: 40, dur: 1.1, type: 'sawtooth', gain: 0.2 }); this.noise({ freq: 300, to: 60, dur: 1.0, gain: 0.16 }); break;
      case 'pickup': this.tone({ freq: 700, dur: 0.08, type: 'triangle', gain: 0.1 }); this.tone({ freq: 1050, dur: 0.09, delay: 0.06, type: 'triangle', gain: 0.09 }); break;
      case 'coin': this.tone({ freq: 1300, dur: 0.06, type: 'square', gain: 0.06 }); break;
      case 'heal': this.tone({ freq: 420, to: 880, dur: 0.3, type: 'sine', gain: 0.11 }); break;
      case 'levelup': [523, 659, 784, 1046].forEach((f, i) => this.tone({ freq: f, dur: 0.22, delay: i * 0.09, type: 'triangle', gain: 0.12 })); break;
      case 'portal': this.tone({ freq: 90, to: 320, dur: 0.7, type: 'sine', gain: 0.16 }); this.noise({ freq: 300, to: 1200, dur: 0.6, gain: 0.07 }); break;
      case 'ui': this.tone({ freq: 880, dur: 0.05, type: 'square', gain: 0.05 }); break;
      case 'buy': this.tone({ freq: 620, dur: 0.07, type: 'triangle', gain: 0.09 }); this.tone({ freq: 930, dur: 0.08, delay: 0.06, type: 'triangle', gain: 0.08 }); break;
      case 'sell': this.tone({ freq: 900, to: 500, dur: 0.14, type: 'triangle', gain: 0.09 }); break;
      case 'error': this.tone({ freq: 200, to: 120, dur: 0.16, type: 'square', gain: 0.08 }); break;
      case 'crate': this.noise({ freq: 400, to: 160, dur: 0.2, gain: 0.13 }); break;
      case 'trap': this.noise({ freq: 2400, to: 700, dur: 0.14, gain: 0.12 }); break;
      case 'enemySwing': this.noise({ freq: 900, to: 300, dur: 0.14, gain: 0.08 }); break;
      case 'enemyShot': this.tone({ freq: 500, to: 260, dur: 0.14, type: 'sawtooth', gain: 0.07 }); break;
      case 'charge': this.tone({ freq: 180, to: 520, dur: 0.22, type: 'sawtooth', gain: 0.09 }); break;
      case 'slam': this.tone({ freq: 100, to: 40, dur: 0.5, type: 'square', gain: 0.2 }); this.noise({ freq: 220, to: 60, dur: 0.5, gain: 0.16 }); break;
      case 'death': this.tone({ freq: 300, to: 50, dur: 1.4, type: 'sawtooth', gain: 0.18 }); break;
      default: break;
    }
  }
}