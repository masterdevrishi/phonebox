import { API, PANEL_HEADERS, bridge, curPage, h, haptic, icon, pages, t } from '../main.js';
import { W } from '../registry.js';
import { dictationErrors, dictationSessions, wakeSessions } from './dictation-session.js';

// Tap-to-talk for Home Assistant: the existing Android Dictation recognizer provides one-shot STT.
const MAX_CHARS = 1000;
const VOICE_REQUEST_TIMEOUT_MS = 40_000;
// Wake word: after a microphone error, try again this much later (a permission error waits for a tap instead)
const WAKE_RETRY_MS = 15_000;
const haVoiceSpeechHandlers = new Set();
let haVoiceSpeechOwner = null;
window.onHaVoiceSpeechChanged = (active) => {
  const owner = haVoiceSpeechOwner;
  const playing = Boolean(active);
  for (const handler of [...haVoiceSpeechHandlers]) handler(playing, owner);
  if (!playing) haVoiceSpeechOwner = null;
};

const haVoiceNativeRequests = new Map();
let haVoiceNativeRequestId = 0;
window.onHaVoiceResult = (result) => {
  const requestId = Number(result?.requestId) || 0;
  const entry = haVoiceNativeRequests.get(requestId);
  if (!entry) return;
  haVoiceNativeRequests.delete(requestId);
  entry.resolve({
    status: Number(result?.status) || 0,
    body: String(result?.body || ''),
  });
};

W['ha-voice'] = {
  needs: [],
  create(box, { o, page, w }) {
    box.classList.add('dc', 'ha-voice');
    const wq = 'widget=' + encodeURIComponent(`${page.id}/${w.id}`);
    const mic = h('button', 'dc-mic', icon('mic'));
    mic.setAttribute('aria-label', t('w.haVoice.tap'));
    const said = h('div', 'dc-text');
    const note = h('div', 'dc-note');
    box.append(mic, said, note);
    note.textContent = '';

    let alive = true;
    let session = 0;
    let watch = 0;
    let processing = false;
    let speechActive = false;
    let ownsSpeech = false;
    let requestGeneration = 0;
    let activeController = null;
    let successTimer = 0;
    let responseTimer = 0;
    let ttsResponsePending = false;
    const RESPONSE_CLEAR_MS = 6000;
    const TTS_CLEAR_MS = 3000;
    const can = !!(bridge && bridge.listen && bridge.canListen);
    const visible = () => !document.body.classList.contains('night') && pages[curPage] === page && !box.closest('.stack-item:not(.active)');
    // Wake word ("Nandi Ji", option `wake`): the phone listens offline for the phrase only, while this page is on
    // screen and the widget is idle; hearing it does what a tap on the microphone does.
    const wakeWanted = o.wake === true && o.control === true;
    const canWake = wakeWanted && can && !!(bridge.wakeWordListen && bridge.canHearWakeWord && bridge.canHearWakeWord());
    let wakeId = 0;
    let wakeRetryAt = 0;
    note.dataset.wake = t('w.haVoice.wakeHint');

    const clearSuccessTimer = () => {
      if (successTimer) clearTimeout(successTimer);
      successTimer = 0;
      mic.classList.remove('success');
    };
    const clearResponseTimer = () => {
      if (responseTimer) clearTimeout(responseTimer);
      responseTimer = 0;
    };
    const clearTemporaryResponse = () => {
      clearResponseTimer();
      ttsResponsePending = false;
      clearSuccessTimer();
      said.textContent = '';
      note.textContent = '';
    };
    const scheduleResponseClear = (generation, delay) => {
      clearResponseTimer();
      responseTimer = setTimeout(() => {
        if (!alive || generation !== requestGeneration) return;
        clearTemporaryResponse();
      }, delay);
    };

    const refreshWatch = () => {
      const active = alive && (session || processing || speechActive || canWake);
      if (active && !watch) watch = setInterval(guard, 500);
      else if (!active && watch) { clearInterval(watch); watch = 0; }
    };
    const endListening = (utteranceId = session) => {
      if (!utteranceId || utteranceId !== session) return;
      dictationSessions.delete(utteranceId);
      session = 0;
      mic.classList.remove('on');
      refreshWatch();
    };
    const invalidateRequest = () => {
      requestGeneration++;
      if (activeController) activeController.abort();
      activeController = null;
      processing = false;
      clearResponseTimer();
      ttsResponsePending = false;
      refreshWatch();
    };
    const stopSpeech = () => {
      ttsResponsePending = false;
      clearResponseTimer();
      if (ownsSpeech && bridge?.stopHaVoice) bridge.stopHaVoice();
      if (haVoiceSpeechOwner === speechChanged) haVoiceSpeechOwner = null;
      ownsSpeech = false;
      speechActive = false;
      refreshWatch();
    };
    const disarmWake = () => {
      if (wakeId) {
        wakeSessions.delete(wakeId);
        bridge.wakeWordStop(wakeId);
      }
      wakeId = 0;
      box.classList.remove('waking');
    };
    const armWake = () => {
      if (!canWake || wakeId || !alive || session || processing || activeController || speechActive || Date.now() < wakeRetryAt) return;
      wakeId = bridge.wakeWordListen() || 0;
      if (wakeId) wakeSessions.set(wakeId, onWake);
    };
    // The wake word's own notes ("getting ready", what it heard, why it stopped): only while the widget is idle
    let wakeNoteTimer = 0;
    const wakeNote = (text, ms = 0) => {
      if (wakeNoteTimer) { clearTimeout(wakeNoteTimer); wakeNoteTimer = 0; }
      if (session || processing || activeController || speechActive) return;
      clearTemporaryResponse();
      said.textContent = '';
      note.textContent = text;
      if (ms) wakeNoteTimer = setTimeout(() => { wakeNoteTimer = 0; if (note.textContent === text) note.textContent = ''; }, ms);
    };
    function onWake(kind, error, id) {
      if (!alive || id !== wakeId) return;
      if (kind === 'loading') { wakeNote(t('w.haVoice.wakeLoading')); return; }
      if (kind === 'ready') {
        box.classList.add('waking');
        if (note.textContent === t('w.haVoice.wakeLoading')) wakeNote('');
        return;
      }
      // something that sounds near "Nandi Ji" but is not it: show what was heard, so a miss can be told apart
      if (kind === 'near') { wakeNote(t('w.haVoice.wakeHeard', { words: error }), 4000); return; }
      wakeSessions.delete(id);
      wakeId = 0;
      box.classList.remove('waking');
      if (kind === 'heard') {
        if (!visible()) { guard(); return; }
        haptic();
        startListening();
      } else if (kind === 'error') {
        // no microphone permission yet: a tap on the microphone asks for it, and arms the wake word again;
        // a model that would not load does not get better by trying again; a busy microphone may
        const [reason, detail] = String(error).split(':');
        wakeRetryAt = reason === 'mic' ? Date.now() + WAKE_RETRY_MS : Infinity;
        if (reason === 'mic') wakeNote(t('w.haVoice.wakeMic'), WAKE_RETRY_MS);
        else if (reason === 'permission') wakeNote(t('w.haVoice.wakePermission'));
        else wakeNote(t('w.haVoice.wakeFailed', { reason: detail || reason }));
      }
      // "stopped": the panel paused or a question started; the next check arms it again when the widget is idle
    }
    const guard = () => {
      if (visible()) { armWake(); refreshWatch(); return; }
      disarmWake();
      if (session) {
        bridge.cancelListening(session);
        endListening();
      }
      if (processing || activeController) {
        invalidateRequest();
      }
      clearTemporaryResponse();
      if (speechActive) {
        stopSpeech();
      }
      refreshWatch();
    };
    const speechChanged = (active, owner) => {
      if (!alive) return;
      if (active && owner === speechChanged) {
        ownsSpeech = true;
        speechActive = true;
      } else {
        if (!active) ownsSpeech = false;
        speechActive = false;
        if (!active && ttsResponsePending && owner === speechChanged) {
          ttsResponsePending = false;
          scheduleResponseClear(requestGeneration, TTS_CLEAR_MS);
        }
      }
      refreshWatch();
    };
    haVoiceSpeechHandlers.add(speechChanged);

    async function process(text) {
      if (!alive || !visible()) { guard(); return; }
      if (o.control !== true) {
        clearTemporaryResponse();
        note.textContent = t('w.haVoice.controlOff');
        scheduleResponseClear(++requestGeneration, RESPONSE_CLEAR_MS);
        return;
      }
      // The recognized transcript is sent directly to the Agent and then to Home Assistant as free text.
      const clean = String(text).replace(/[\u0000-\u001f\u007f-\u009f\u2028\u2029]+/g, ' ').trim()
        .split(/\s+/).filter(Boolean).join(' ');
      if (!clean) {
        clearTemporaryResponse();
        note.textContent = t('w.dictate.noMatch');
        scheduleResponseClear(++requestGeneration, RESPONSE_CLEAR_MS);
        return;
      }
      if (clean.length > MAX_CHARS) {
        clearTemporaryResponse();
        note.textContent = t('w.haVoice.tooLong');
        scheduleResponseClear(++requestGeneration, RESPONSE_CLEAR_MS);
        return;
      }

      invalidateRequest();
      const generation = ++requestGeneration;
      processing = true;
      clearTemporaryResponse();
      mic.classList.add('processing');
      mic.setAttribute('aria-busy', 'true');
      refreshWatch();
      const ctl = new AbortController();
      activeController = ctl;
      let deadlineExpired = false;
      const timer = setTimeout(() => {
        deadlineExpired = true;
        ctl.abort();
      }, VOICE_REQUEST_TIMEOUT_MS);
      let body = null;
      let responseStatus = 0;
      try {
        let r;
        if (bridge?.postHaVoice) {
          const nativeRequestId = ++haVoiceNativeRequestId;
          const native = await new Promise((resolve, reject) => {
            const entry = {
              resolve,
              reject,
              abort: () => {
                haVoiceNativeRequests.delete(nativeRequestId);
                bridge.cancelHaVoice?.(nativeRequestId);
                reject(new DOMException('Aborted', 'AbortError'));
              },
            };
            haVoiceNativeRequests.set(nativeRequestId, entry);
            if (ctl.signal.aborted) entry.abort();
            else ctl.signal.addEventListener('abort', entry.abort, { once: true });
            let accepted = false;
            try {
              accepted = bridge.postHaVoice(
                nativeRequestId,
                `/api/conversation/process?${wq}`,
                JSON.stringify({ text: clean }),
                VOICE_REQUEST_TIMEOUT_MS,
              ) === true;
            } catch (_) {
              accepted = false;
            }
            if (!accepted) {
              haVoiceNativeRequests.delete(nativeRequestId);
              reject(new Error('Native request could not be started'));
            }
          });
          const status = native.status;
          r = {
            ok: status >= 200 && status < 300,
            status,
            json: async () => {
              const text = native.body.trim();
              return text ? JSON.parse(text) : null;
            },
          };
        } else {
          r = await fetch(`${API}/conversation/process?${wq}`, {
            method: 'POST', cache: 'no-store', signal: ctl.signal,
            body: JSON.stringify({ text: clean }),
            headers: {
              ...PANEL_HEADERS,
              'Content-Type': 'application/json',
              'X-PhoneBox-Timeout': String(VOICE_REQUEST_TIMEOUT_MS),
            },
          });
        }
        responseStatus = r.status;
        try { body = await r.json(); } catch (_) {}
        if (!alive || generation !== requestGeneration) return;
        if (!visible()) { guard(); return; }
        if (!r.ok) throw new Error(body?.error || `HTTP ${r.status}`);
        const answer = typeof body?.reply === 'string' ? body.reply.trim() : '';
        if (!answer) throw new Error(t('w.haVoice.noReply'));
        if (alive && visible() && generation === requestGeneration) {
          said.textContent = answer;
          note.textContent = '';
          mic.classList.remove('success');
          void mic.offsetWidth;
          mic.classList.add('success');
          clearTimeout(successTimer);
          successTimer = setTimeout(() => mic.classList.remove('success'), 900);
          if (o.tts === true && bridge?.speakHaVoice) {
            ttsResponsePending = true;
            haVoiceSpeechOwner = speechChanged;
            const started = bridge.speakHaVoice(answer, String(o.language || '').trim());
            if (started === true) {
              ownsSpeech = true;
              speechActive = true;
            } else {
              ttsResponsePending = false;
              if (haVoiceSpeechOwner === speechChanged) haVoiceSpeechOwner = null;
              ownsSpeech = false;
              speechActive = false;
              scheduleResponseClear(generation, TTS_CLEAR_MS);
            }
            refreshWatch();
          } else {
            scheduleResponseClear(generation, RESPONSE_CLEAR_MS);
          }
        }
      } catch (e) {
        if (alive && visible() && generation === requestGeneration) {
          const errorCode = body?.errorCode;
          let message = '';
          if (e?.name === 'AbortError' && deadlineExpired) message = t('w.haVoice.timeout');
          else if (errorCode) {
            const key = ({
              widgetDisabled: 'w.haVoice.widgetDisabled',
              nothingRecognized: 'w.haVoice.nothingRecognized',
              textTooLong: 'w.haVoice.tooLong',
              setupRequired: 'w.haVoice.setupRequired',
              responseTooLarge: 'w.haVoice.responseTooLarge',
              noReply: 'w.haVoice.noReply',
              timeout: 'w.haVoice.timeout',
              upstream: 'w.haVoice.didNotAnswer',
              unreadable: 'w.haVoice.unreadable',
              didNotAnswer: 'w.haVoice.didNotAnswer',
            })[errorCode];
            message = key ? t(key) : '';
          }
          if (!message) {
            const legacy = String(body?.error || e?.message || '').trim();
            const legacyKey = ({
              'the Home Assistant voice widget is not enabled': 'w.haVoice.widgetDisabled',
              'voice control is turned off': 'w.haVoice.controlOff',
              'nothing was recognized': 'w.haVoice.nothingRecognized',
              'the text is too long': 'w.haVoice.tooLong',
              'Set up Home Assistant in Settings › General': 'w.haVoice.setupRequired',
              'Home Assistant returned too much text': 'w.haVoice.responseTooLarge',
              'Home Assistant returned no spoken reply': 'w.haVoice.noReply',
              'Home Assistant did not answer': 'w.haVoice.didNotAnswer',
              'Home Assistant returned an unreadable answer': 'w.haVoice.unreadable',
            })[legacy];
            message = legacyKey ? t(legacyKey) : (legacy || t('w.offline'));
          }
          said.textContent = '';
          note.textContent = message;
          scheduleResponseClear(generation, RESPONSE_CLEAR_MS);
        }
      } finally {
        clearTimeout(timer);
        mic.classList.remove('processing');
        mic.removeAttribute('aria-busy');
        if (activeController === ctl) activeController = null;
        if (generation === requestGeneration) {
          processing = false;
          refreshWatch();
        }
      }
    }

    function onSpeech(kind, text, utteranceId) {
      if (!alive || utteranceId !== session) return;
      if (kind === 'ready') {
        clearTemporaryResponse();
        said.textContent = '';
        note.textContent = t('w.dictate.listening');
      } else if (kind === 'partial') {
        clearTemporaryResponse();
        said.textContent = text;
        note.textContent = '';
      } else if (kind === 'final') {
        endListening(utteranceId);
        if (!visible()) { guard(); return; }
        if (text.trim()) process(text);
        else { said.textContent = ''; note.textContent = t('w.dictate.noMatch'); }
      } else if (kind === 'error') {
        endListening(utteranceId);
        if (!visible()) { guard(); return; }
        invalidateRequest();
        clearTemporaryResponse();
        if (text !== 'cancelled') {
          note.textContent = t(dictationErrors[text] || 'w.dictate.noMatch');
          scheduleResponseClear(requestGeneration, RESPONSE_CLEAR_MS);
        } else {
          note.textContent = '';
        }
      }
    }

    mic.onclick = () => {
      haptic();
      if (o.control !== true) {
        clearTemporaryResponse();
        note.textContent = t('w.haVoice.controlOff');
        scheduleResponseClear(++requestGeneration, RESPONSE_CLEAR_MS);
        return;
      }
      if (!can) {
        clearTemporaryResponse();
        note.textContent = t('w.haVoice.update');
        scheduleResponseClear(++requestGeneration, RESPONSE_CLEAR_MS);
        return;
      }
      if (wakeRetryAt === Infinity) wakeRetryAt = 0; // the tap asks for the microphone; the wake word may try again
      invalidateRequest();
      clearTemporaryResponse();
      if (speechActive) stopSpeech();
      if (session) { bridge.stopListening(session); return; }
      startListening();
    };

    // The question itself, with the phone's usual recognizer (a tap on the microphone, or the wake word heard)
    function startListening() {
      disarmWake();
      if (!bridge.canListen()) { said.textContent = ''; note.textContent = t('w.dictate.unavailable'); return; }
      const lang = String(o.language || '').trim();
      // names to hear right ("NextGen", not "Next 10"); an older app has only listen()
      const words = Array.isArray(o.words) ? o.words.filter((w) => typeof w === 'string' && w.trim()).slice(0, 50) : [];
      session = (words.length && bridge.listenFor
        ? bridge.listenFor(lang, o.offline === true, JSON.stringify(words))
        : bridge.listen(lang, o.offline === true)) || 0;
      if (!session) return;
      dictationSessions.set(session, onSpeech);
      refreshWatch();
      mic.classList.add('on');
    }

    if (!can) mic.setAttribute('aria-description', t('w.haVoice.update'));
    else if (wakeWanted && !canWake) note.textContent = t('w.haVoice.wakeUpdate');
    refreshWatch();

    return {
      update() { guard(); },
      destroy() {
        disarmWake();
        alive = false;
        if (session) {
          bridge.cancelListening(session);
          endListening();
        }
        invalidateRequest();
        clearTemporaryResponse();
        if (speechActive) stopSpeech();
        clearTimeout(successTimer);
        haVoiceSpeechHandlers.delete(speechChanged);
        if (watch) clearInterval(watch);
        watch = 0;
      },
    };
  },
};
