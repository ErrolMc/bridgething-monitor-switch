import { asJson, defineExtension, json, type Device } from '@bridgething/extension';
import { DisplayHost, type Display } from './display';

type Action = 'off' | 'on' | 'toggle' | 'extend';
type Command = { action: Action | 'refresh' };

// what the car thing hears
export type StateMessage = {
  type: 'state';
  match: string;
  displays: Display[];
  // the helper holds the layout from before "off", so "on" puts it back exactly
  snapshot: boolean;
  busy: Action | null;
};
export type ResultMessage = { type: 'result'; action: Action; ok: boolean; text: string };
export type ErrorMessage = { type: 'error'; message: string };

const POLL_MS = 2_000;
// SetDisplayConfig can take a few seconds while the screens re-sync
const ACTION_MS = 20_000;
const DEFAULT_MATCH = 'AW2721D';
const ACTIONS: readonly string[] = ['off', 'on', 'toggle', 'extend'];

let timer: ReturnType<typeof setInterval> | undefined;
let host: DisplayHost | undefined;

defineExtension({
  start(ctx) {
    const displays = new DisplayHost(ctx.log);
    host = displays;
    let polling = false;
    let busy: Action | null = null;
    let last: StateMessage | null = null;
    let lastSent = '';
    let lastError = '';

    const matchFor = (device?: Device) => {
      const from = device ?? ctx.devices.find(d => d.connected && d.active);
      const value = from ? ctx.config(from).monitor?.trim() : '';
      return value || DEFAULT_MATCH;
    };
    const isTarget = (display: Display, match: string) => display.name.toLowerCase().includes(match.toLowerCase());
    const anyActive = () => ctx.devices.some(device => device.connected && device.active);

    const report = (err: unknown, device?: Device) => {
      const message = err instanceof Error ? err.message : String(err);
      if (message !== lastError) ctx.log.warn(message);
      lastError = message;
      lastSent = '';
      const payload = json({ type: 'error', message } satisfies ErrorMessage);
      if (device) device.send(payload);
      else ctx.broadcast(payload);
    };

    const publish = (state: StateMessage, force = false) => {
      const text = JSON.stringify(state);
      if (!force && text === lastSent) return;
      lastSent = text;
      ctx.broadcast(json(state));
    };

    const status = async (device?: Device): Promise<StateMessage> => {
      const reply = await displays.request('status');
      if (reply.type === 'error') throw new Error(reply.message);
      if (reply.type !== 'status') throw new Error(`unexpected reply ${reply.type}`);
      lastError = '';
      last = { type: 'state', match: matchFor(device), displays: reply.displays, snapshot: reply.snapshot, busy };
      return last;
    };

    // the helper only runs while some car thing has this app open
    const poll = async (force = false) => {
      if (polling || !anyActive()) return;
      polling = true;
      try {
        publish(await status(), force);
      } catch (err) {
        report(err);
      } finally {
        polling = false;
      }
    };

    const act = async (device: Device, requested: Action) => {
      const reply = (ok: boolean, text: string, action: Action = requested) =>
        device.send(json({ type: 'result', action, ok, text } satisfies ResultMessage));

      if (busy) return reply(false, `Still busy turning the monitor ${busy === 'off' ? 'off' : 'on'}.`);
      const match = matchFor(device);
      busy = requested;
      if (last) publish({ ...last, busy });
      try {
        const before = await status(device);
        const target = before.displays.find(d => isTarget(d, match));
        const action: Action = requested === 'toggle' ? (target?.on ? 'off' : 'on') : requested;

        if (action === 'on' && target?.on) {
          reply(true, `${target.name} is already on.`, action);
          return;
        }

        const command = action === 'off' ? `off ${match}` : action;
        const result = await displays.request(command, ACTION_MS);
        if (result.type === 'error') throw new Error(result.message);
        if (result.type !== 'result') throw new Error(`unexpected reply ${result.type}`);
        ctx.log.info(`${action}: ${result.text}`);

        const after = await status(device);
        const now = after.displays.find(d => isTarget(d, match));
        // judge by what Windows reports now, not by the helper's wording
        let text = sentence(result.text);
        let ok: boolean;
        if (action === 'on') {
          ok = !!now?.on;
          if (!ok) {
            text += now?.connected
              ? ` ${match} is still off in Windows.`
              : ` Windows can't see ${match}. Switch the monitor's input to DisplayPort, then try again.`;
          }
        } else if (action === 'off') {
          ok = !now?.on;
        } else {
          ok = !result.text.startsWith('FAILED');
        }
        reply(ok, text, action);
      } catch (err) {
        report(err, device);
      } finally {
        busy = null;
        void poll(true);
      }
    };

    ctx.on('device', event => {
      if (event.type === 'disconnected' || !event.device.active) return;
      // a device that just opened the app has none of the state sent so far
      void poll(true);
    });

    ctx.on('config', (_device, key) => {
      if (key === 'monitor') void poll(true);
    });

    ctx.on('message', (device, message) => {
      const command = asJson<Command>(message);
      if (!command || typeof command.action !== 'string') return;
      if (command.action === 'refresh') return void poll(true);
      if (ACTIONS.includes(command.action)) void act(device, command.action);
    });

    timer = setInterval(() => void poll(), POLL_MS);
  },
  async stop() {
    clearInterval(timer);
    await host?.stop();
  },
});

// "turned off AW2721D" reads better on the screen as "Turned off AW2721D."
function sentence(text: string): string {
  const trimmed = text.trim();
  if (!trimmed) return trimmed;
  const capital = trimmed[0].toUpperCase() + trimmed.slice(1);
  return /[.!?)]$/.test(capital) ? capital : `${capital}.`;
}
