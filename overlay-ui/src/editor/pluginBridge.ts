import type { Incoming } from './bridge';

export const pluginEditor = () => location.port === '5261';
let listener: ((m: Incoming) => void) | null = null;
let pending = Promise.resolve();
let inFlightWrites = 0;
let mirrorTimer = 0;
let mirrorInFlight = false;
let liveBlobUrl: string | null = null;
let lastBlob: Blob | null = null;
let held: string | null = null;
let lastRevision = '';
let lastDoc = '';
let lastGames = '';
let docTick = false;

export async function privateApi(path: string, body?: unknown) {
  const response = await fetch('/api/private/' + path, body === undefined ? {} : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || 'That operation could not finish.');
  return data;
}

function emit(type: string, body: unknown) { listener?.({type,body} as Incoming); }

function blobToDataUrl(blob: Blob): Promise<string> {
  return new Promise<string>((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result));
    r.onerror = reject;
    r.readAsDataURL(blob);
  });
}

function revokeLiveUrl() {
  if (liveBlobUrl) {
    URL.revokeObjectURL(liveBlobUrl);
    liveBlobUrl = null;
  }
}

async function picture(live: boolean) {
  if (mirrorInFlight) return;
  mirrorInFlight = true;
  try {
    const res = await fetch('http://127.0.0.1:5260/mirror.jpg', { cache: 'no-store' });
    if (!res.ok) return;
    const blob = await res.blob();
    if (live && !mirrorTimer) return;
    lastBlob = blob;
    const nextUrl = URL.createObjectURL(blob);
    revokeLiveUrl();
    liveBlobUrl = nextUrl;
    emit('still', { src: nextUrl, live });
  } catch { /* OBS has not produced a frame yet. */ }
  finally { mirrorInFlight = false; }
}

export function pluginSend(type: string, body: Record<string,unknown>) {
  if (type === 'openSettings') { window.dispatchEvent(new Event('overlay-connections')); return; }
  if (type === 'copyUrl') {
    navigator.clipboard.writeText('http://127.0.0.1:5260/' + (body.which === 'spotify' ? 'spotify/' : ''))
      .then(() => emit('copied', { which: body.which })).catch(() => emit('toast', { text: 'Select the address and copy it.' })); return;
  }
  if (type === 'mirror') {
    if (mirrorTimer) clearInterval(mirrorTimer);
    mirrorTimer = 0;
    if (body.on) {
      mirrorTimer = window.setInterval(() => void picture(true), 500);
      void picture(true);
    } else if (lastBlob) {
      const snap = lastBlob;
      void blobToDataUrl(snap).then((src) => {
        held = src;
        try { localStorage.setItem('overlay-held-picture', src); } catch { /* storage full or restricted */ }
        revokeLiveUrl();
        emit('still', { src: held, live: false });
      }).catch(() => emit('still', { src: held, live: false }));
    } else {
      emit('still', { src: held, live: false });
    }
    return;
  }
  const isWrite = type === 'commit' || type === 'makeLive';
  if (isWrite) inFlightWrites++;
  const work = async () => {
    try {
      const result = await privateApi('bridge', { v: 1, type, body });
      const rev = typeof result?.body?.revision === 'string' ? result.body.revision : '';
      if (rev) lastRevision = rev;
      if (type === 'commit') lastDoc = JSON.stringify(body.doc);
      if (type === 'ready') {
        lastDoc = JSON.stringify(result.body.doc);
        lastGames = JSON.stringify(result.body.games ?? []);
        try { held = localStorage.getItem('overlay-held-picture'); } catch { held = null; }
      }
      emit(result.type, result.body);
      if (type === 'ready' && held) emit('still', { src: held, live: false });
    } catch (e) {
      const text = e instanceof Error ? e.message : 'Could not connect to the overlay service.';
      emit(type === 'describe' ? 'describeFailed' : type === 'addImage' ? 'imageFailed' : type === 'addSound' ? 'soundFailed' : 'error', { name: body.name, text });
    } finally {
      if (isWrite) inFlightWrites = Math.max(0, inFlightWrites - 1);
    }
  };
  if (type === 'describe') void work();
  else pending = pending.then(work, work);
}

export function pluginListen(fn: (m: Incoming) => void) {
  listener = fn;
  window.setInterval(async () => {
    if (docTick) return;
    docTick = true;
    try {
      if (inFlightWrites === 0) {
        const snap = await (await fetch('/overlay/scenes.json', { cache: 'no-store' })).json();
        const rev = typeof snap.revision === 'string' ? snap.revision : '';
        if (rev) {
          if (lastRevision && rev !== lastRevision && inFlightWrites === 0) {
            lastRevision = rev;
            lastDoc = JSON.stringify(snap.doc);
            emit('doc', { doc: snap.doc });
          } else if (!lastRevision) {
            lastRevision = rev;
          }
        } else {
          const key = JSON.stringify(snap.doc);
          if (lastDoc && key !== lastDoc && inFlightWrites === 0) {
            lastDoc = key;
            emit('doc', { doc: snap.doc });
          }
        }
      }
      const games = await privateApi('games');
      const gamesKey = JSON.stringify(games);
      if (gamesKey !== lastGames) {
        lastGames = gamesKey;
        emit('games', { games });
      }
    } catch { /* The next tick recovers after runtime restart. */ }
    finally { docTick = false; }
  }, 1200);
}
