// One playback timeline, with an independent segment cursor for each camera/audio track.
export const finite = value => Number.isFinite(Number(value)) ? Number(value) : 0;

/** Finds the segment and local position corresponding to a continuous playback position. */
export function locate(parts, seconds) {
  if (!parts.length || seconds < 0) return null;
  const index = parts.findIndex((p, i) => seconds >= p.start && (seconds < p.start + p.duration || i === parts.length - 1 && seconds === p.start + p.duration));
  return index < 0 ? null : { index, local: Math.max(0, seconds - parts[index].start) };
}

/** Formats a continuous playback position without wrapping at twenty-four hours. */
export function time(seconds) {
  const ms = Math.max(0, Math.round(finite(seconds) * 1000));
  return `${String(Math.floor(ms / 3600000)).padStart(2, '0')}:${String(Math.floor(ms / 60000) % 60).padStart(2, '0')}:${String(Math.floor(ms / 1000) % 60).padStart(2, '0')}.${String(ms % 1000).padStart(3, '0')}`;
}

/** Validates and parses a clock-formatted or numeric playback position. */
export function parseTime(value) {
  if (/^\d+(?:[.,]\d+)?$/.test(value)) return Number(value.replace(',', '.'));
  const match = /^(\d+):([0-5]\d):([0-5]\d)(?:[.,](\d{1,3}))?$/.exec(value);
  if (!match) throw Error('Use hh:mm:ss.fff ou segundos.');
  return Number(match[1]) * 3600 + Number(match[2]) * 60 + Number(match[3]) + Number((match[4] || '').padEnd(3, '0')) / 1000;
}

/** Synchronizes all camera and audio segment cursors to a single playback timeline. */
export class Player {

  /** Initializes the component state and its playback callbacks. */
  constructor(onTick, onState) {
    this.tracks = []; this.position = 0; this.duration = 0; this.playing = false;
    this.speed = 1; this.offset = 0; this.alignment=[];this.onTick = onTick; this.onState = onState;
    this.last = performance.now(); this.animate = this.animate.bind(this); this.frame = requestAnimationFrame(this.animate);
  }

  /** Loads recording tracks and resets their shared playback position. */
  load(tracks, duration) { this.pause(); this.tracks = tracks; this.duration = duration; this.seek(0); }

  /** Starts playback without waiting for an analysis acknowledgment. */
  async play() {
    if (!this.duration || !this.tracks.length) return;
    if (this.position >= this.duration) this.seek(0);
    this.playing = true; this.last = performance.now(); this.onState(true);
    this.sync(true);
  }

  /** Pauses every media track while preserving the current timeline position. */
  pause() { this.playing = false; for (const track of this.tracks) track.element.pause(); this.onState(false); }

  /** Moves every media cursor to a validated shared recording position. */
  seek(value) { this.position = Math.max(0, Math.min(this.duration, finite(value))); this.last = performance.now(); this.sync(true); this.onTick(this.position); }

  /** Applies the selected playback speed to all active media tracks. */
  setSpeed(value) { this.speed = value; for (const track of this.tracks) track.element.playbackRate = value; }

  /** Resolves the validated block offset and manual offset for an external audio cursor. */
  audioPosition(position,kind){if(kind!=='audio')return position;const block=this.alignment.find(block=>position>=block.Start&&position<block.Start+block.Duration);return position-(this.offset+(block?.OffsetMs||0))/1000;}

  /** Selects the current file for each track and corrects segment or clock drift. */
  sync(force = false) {
    for (const track of this.tracks) {
      // Positive offset means that external audio is delayed on the playback timeline,
      // matching v366's adelay semantics used by extraction.
      const wanted = this.audioPosition(this.position,track.kind);
      const at = locate(track.parts, wanted), media = track.element;
      if (!at) { media.pause(); continue; }
      const changed = at.index !== track.current;
      if (changed) { track.current = at.index; media.src = track.parts[at.index].url; media.load(); }
      if (changed || force || Math.abs(media.currentTime - at.local) > .18) {
        try { media.currentTime = at.local; } catch { /* metadata load below repeats the seek */ }
        if (media.readyState === 0) media.addEventListener('loadedmetadata', () => {
          const current = locate(track.parts, this.audioPosition(this.position,track.kind));
          if (current && current.index === track.current) media.currentTime = current.local;
        }, { once: true });
      }
      media.playbackRate = this.speed;
      if (this.playing && media.paused && !media.ended) media.play().catch(error => {
        this.pause(); this.onError?.('Não foi possível reproduzir o formato de áudio/vídeo: ' + error.message);
      });
      else if (!this.playing) media.pause();
    }
  }

  /** Advances the shared timeline only while media is ready and playback remains active. */
  animate(now) {
    const elapsed = Math.min(.25, (now - this.last) / 1000); this.last = now;
    if (this.playing) {
      const buffering = this.tracks.some(t => {
        const at = locate(t.parts, this.audioPosition(this.position,t.kind));
        return at && t.element.readyState < 3 && !t.element.error;
      });
      if (!buffering) this.position = Math.min(this.duration, this.position + elapsed * this.speed);
      this.sync(); this.onTick(this.position);
      if (this.position >= this.duration) this.pause();
    }
    this.frame = requestAnimationFrame(this.animate);
  }

  /** Releases loaded media resources and clears the current playback tracks. */
  close() { this.pause(); for (const t of this.tracks) { t.element.removeAttribute('src'); t.element.load(); } this.tracks = []; }
}
