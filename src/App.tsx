import { BridgethingClient } from '@bridgething/client';
import { useEffect, useMemo } from 'react';
import { daemonUrl } from './daemon';
import { isTarget, useMonitor, type Action, type Display, type Result } from './monitor';

type Mode = 'pc' | 'laptop';

export default function App() {
  const client = useMemo(() => new BridgethingClient({ url: daemonUrl() }), []);
  const { linked, state, result, error, busy, send } = useMonitor(client);

  const target = state ? state.displays.find(d => isTarget(d, state.match)) ?? null : null;
  const mode: Mode | null = state ? (target?.on ? 'pc' : 'laptop') : null;
  const ready = linked && state !== null && busy === null;
  const label = state ? shortName(target?.name ?? state.match) : 'the monitor';

  // the car thing's controls: press the wheel to switch, preset 1 for PC, preset 2 for Laptop
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.repeat) return;
      let action: Action | null = null;
      if (event.key === 'Enter') action = 'toggle';
      else if (event.key === '1') action = 'on';
      else if (event.key === '2') action = 'off';
      if (!action) return;
      // keeps a focused button from also clicking
      event.preventDefault();
      if (ready) send(action);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [ready, send]);

  if (!linked) {
    return (
      <main className="flex h-full w-full flex-col items-center justify-center gap-4 bg-bg px-20 text-center text-off-white">
        <div className="font-display text-screen-title font-medium tracking-display">Open BridgeThing on your PC to control the monitor</div>
        <div className="max-w-[560px] text-row text-soft">
          monitor-switch turns your monitor on and off in Windows, so it needs the BridgeThing desktop app running, with this app's
          extension enabled.
        </div>
      </main>
    );
  }

  return (
    <main className="flex h-full w-full flex-col bg-bg px-7 pt-4 pb-5 text-off-white">
      <header className="flex h-10 shrink-0 items-center justify-between">
        <h1 className="font-display text-title font-medium tracking-display">Monitor</h1>
        <div className="font-mono text-hint tracking-wider text-dim uppercase">press wheel to switch · 1 PC · 2 Laptop</div>
      </header>

      <section className="mt-3 grid h-[208px] shrink-0 grid-cols-2 gap-4">
        <ModeButton
          title="PC"
          subtitle={`${label} on in Windows`}
          active={mode === 'pc'}
          working={busy === 'on' || (busy === 'toggle' && mode === 'laptop')}
          workingText={`Turning ${label} on`}
          disabled={!ready}
          onPress={() => send('on')}
        />
        <ModeButton
          title="Laptop"
          subtitle={`${label} off in Windows`}
          active={mode === 'laptop'}
          working={busy === 'off' || (busy === 'toggle' && mode === 'pc')}
          workingText={`Turning ${label} off`}
          disabled={!ready}
          onPress={() => send('off')}
        />
      </section>

      <section className="mt-4 grid shrink-0 grid-cols-2 gap-4">
        {state
          ? orderDisplays(state.displays, state.match).map(display => (
              <DisplayCard key={display.name} display={display} target={isTarget(display, state.match)} />
            ))
          : [0, 1].map(i => <div key={i} className="h-[76px] rounded-2xl bg-neutral-soft" />)}
        {state && !target && <MissingCard match={state.match} />}
      </section>

      <footer className="mt-auto flex items-end justify-between gap-6">
        <Status result={result} error={error} busy={busy} loaded={state !== null} target={target} label={label} />
        <button
          type="button"
          className="shrink-0 rounded-full border border-edge px-4 py-2 text-body text-soft active:bg-neutral-soft disabled:opacity-40"
          disabled={!ready}
          onClick={() => send('extend')}
        >
          Restore all screens
        </button>
      </footer>
    </main>
  );
}

function ModeButton(props: {
  title: string;
  subtitle: string;
  active: boolean;
  working: boolean;
  workingText: string;
  disabled: boolean;
  onPress(): void;
}) {
  const { title, subtitle, active, working, workingText, disabled, onPress } = props;
  const tone = active ? 'border-accent bg-accent-soft' : 'border-rule-strong bg-transparent';
  return (
    <button
      type="button"
      disabled={disabled}
      onClick={onPress}
      className={`flex flex-col items-start justify-between rounded-3xl border-2 p-6 text-left transition-colors active:bg-neutral-soft ${tone} ${disabled && !working ? 'opacity-60' : ''}`}
    >
      <div className="flex w-full items-center justify-between">
        <span className={`font-mono text-hint tracking-wider uppercase ${active ? 'text-accent' : 'text-dim'}`}>
          {working ? 'working' : active ? 'active now' : 'tap to switch'}
        </span>
        <span className={`h-3 w-3 rounded-full ${active ? 'bg-accent' : 'bg-edge'} ${working ? 'animate-pulse' : ''}`} />
      </div>
      <div>
        <div className="font-display text-[64px] leading-none font-semibold tracking-display">{title}</div>
        <div className={`mt-2 text-row ${active ? 'text-near' : 'text-soft'}`}>{working ? `${workingText}…` : subtitle}</div>
      </div>
    </button>
  );
}

function DisplayCard({ display, target }: { display: Display; target: boolean }) {
  const [text, tone] = display.on
    ? [display.main ? 'On · main display' : 'On', 'text-ok']
    : display.connected
      ? ['Off in Windows', 'text-warn']
      : ['Not connected', 'text-dim'];
  return (
    <div className={`flex h-[76px] flex-col justify-center rounded-2xl px-5 ${target ? 'bg-accent-soft' : 'bg-neutral-soft'}`}>
      <div className="flex items-baseline justify-between gap-3">
        <span className="truncate text-row-lg font-medium">{display.name}</span>
        <span className="shrink-0 font-mono text-hint text-dim">{display.on
            ? `${display.width}×${display.height}${display.rotation % 180 ? ' portrait' : ''}`
            : display.connection}</span>
      </div>
      <div className={`mt-1 text-body ${tone}`}>{text}</div>
    </div>
  );
}

function MissingCard({ match }: { match: string }) {
  return (
    <div className="flex h-[76px] flex-col justify-center rounded-2xl bg-accent-soft px-5">
      <span className="truncate text-row-lg font-medium">{match}</span>
      <div className="mt-1 text-body text-dim">Not connected to this PC</div>
    </div>
  );
}

function Status(props: {
  result: Result | null;
  error: string | null;
  busy: Action | null;
  loaded: boolean;
  target: Display | null;
  label: string;
}) {
  const { result, error, busy, loaded, target, label } = props;
  let text: string;
  let tone = 'text-soft';
  if (error) {
    text = `Problem: ${error}`;
    tone = 'text-warn';
  } else if (busy) {
    text = busy === 'extend' ? 'Restoring all screens…' : 'Switching…';
  } else if (result) {
    text = result.text;
    tone = result.ok ? 'text-near' : 'text-warn';
  } else if (!loaded) {
    text = 'Asking your PC about its monitors…';
  } else if (!target) {
    text = `Windows can't see ${label}. It may be showing another input.`;
  } else {
    text = target.on ? `${label} is on. Tap Laptop before you switch it to HDMI.` : `${label} is off. Switch it to DisplayPort, then tap PC.`;
  }
  return <div className={`line-clamp-2 min-w-0 text-row ${tone}`}>{text}</div>;
}

// the monitor this app switches comes first
function orderDisplays(displays: Display[], match: string) {
  return [...displays].sort((a, b) => Number(isTarget(b, match)) - Number(isTarget(a, match)));
}

// "Dell AW2721D" fits the buttons better as "AW2721D"
function shortName(name: string) {
  return name.replace(/^dell\s+/i, '');
}
