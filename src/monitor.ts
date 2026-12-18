import type { BridgethingClient, CapabilitiesSnapshot } from '@bridgething/client';
import { useCallback, useEffect, useRef, useState } from 'react';

export type Display = {
  name: string;
  connection: string;
  connected: boolean;
  on: boolean;
  main: boolean;
  width: number;
  height: number;
  rotation: number;
  x: number;
  y: number;
};

export type Action = 'off' | 'on' | 'toggle' | 'extend';

export type State = {
  match: string;
  displays: Display[];
  snapshot: boolean;
  busy: Action | null;
};

export type Result = { action: Action; ok: boolean; text: string; at: number };

type Message =
  | ({ type: 'state' } & State)
  | { type: 'result'; action: Action; ok: boolean; text: string }
  | { type: 'error'; message: string };

// a result normally comes back in a second or two; this only unsticks the buttons if it never does
const PENDING_MS = 25_000;

export function isTarget(display: Display, match: string) {
  return display.name.toLowerCase().includes(match.toLowerCase());
}

export function useMonitor(client: BridgethingClient) {
  const [linked, setLinked] = useState(false);
  const [state, setState] = useState<State | null>(null);
  const [result, setResult] = useState<Result | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState<Action | null>(null);
  const linkedRef = useRef(false);
  const pendingTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  const clearPending = useCallback(() => {
    clearTimeout(pendingTimer.current);
    pendingTimer.current = undefined;
    setPending(null);
  }, []);

  useEffect(() => {
    let disposed = false;
    const link = (available: boolean) => {
      if (disposed) return;
      linkedRef.current = available;
      setLinked(available);
      if (!available) {
        setState(null);
        clearPending();
      }
    };
    const apply = (snap: CapabilitiesSnapshot) => link(snap.capabilities.available.forward);
    const check = async () => {
      try {
        const caps = await client.capabilities.get();
        link(caps.ok && caps.response.capabilities.available.forward);
      } catch {
        link(false);
      }
    };
    void check();
    const poll = setInterval(check, 3000);
    const offCaps = client.capabilities.subscribePartial({ snapshot: apply, update: apply });

    const offForward = client.forward.onJson(raw => {
      const msg = raw as Message;
      if (msg.type === 'state') {
        if (!linkedRef.current) return;
        setState({ match: msg.match, displays: msg.displays, snapshot: msg.snapshot, busy: msg.busy });
        setError(null);
      } else if (msg.type === 'result') {
        setResult({ action: msg.action, ok: msg.ok, text: msg.text, at: Date.now() });
        setError(null);
        clearPending();
      } else if (msg.type === 'error') {
        setError(msg.message);
        clearPending();
      }
    });

    return () => {
      disposed = true;
      linkedRef.current = false;
      clearInterval(poll);
      clearTimeout(pendingTimer.current);
      offCaps();
      offForward();
    };
  }, [client, clearPending]);

  // forwards sent while unlinked are dropped, so ask again on every link
  useEffect(() => {
    if (linked) void client.forward.json({ action: 'refresh' });
  }, [client, linked]);

  const send = useCallback(
    (action: Action) => {
      if (!linkedRef.current) return;
      setPending(action);
      clearTimeout(pendingTimer.current);
      pendingTimer.current = setTimeout(() => {
        setPending(null);
        setError('Your PC did not answer. Check that BridgeThing is running there.');
      }, PENDING_MS);
      void client.forward.json({ action });
    },
    [client],
  );

  const busy = pending ?? state?.busy ?? null;
  return { linked, state, result, error, busy, send };
}
