import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { api, ApiError, type AiProvider, type ChatResponse, type ChatTurn } from '../api/client';

interface Message {
  role: 'user' | 'assistant';
  content: string;
  error?: boolean;
  /** Which model answered and how long it took, e.g. "qwen2.5:7b (Local model) · 12.4 s". */
  meta?: string;
}

/** Renders the model's **bold** markers as <strong>; everything else stays plain text (no HTML injection). */
function formatAnswer(text: string): ReactNode[] {
  return text.split(/(\*\*[^*]+\*\*)/g).map((part, i) =>
    part.startsWith('**') && part.endsWith('**') && part.length > 4
      ? <strong key={i}>{part.slice(2, -2)}</strong>
      : part);
}

const SUGGESTIONS = [
  'What is my total revenue this year?',
  'Top 5 products by quantity sold',
  'Which city has the most customers?',
  'Show products with low stock',
];

/** The model picked last time (this device only). */
const PROVIDER_KEY = 'erp.ai.provider';

function savedProvider(): string {
  try { return localStorage.getItem(PROVIDER_KEY) ?? ''; } catch { return ''; }
}

function saveProvider(name: string) {
  try { localStorage.setItem(PROVIDER_KEY, name); } catch { /* private mode: not remembered */ }
}

function describe(res: ChatResponse, providers: AiProvider[]): string | undefined {
  if (!res.model) return undefined;
  const label = providers.find((p) => p.name === res.provider)?.label ?? res.provider;
  const time = res.cached ? 'cached' : `${(res.latency_ms / 1000).toFixed(1)} s`;
  return `${res.model}${label ? ` (${label})` : ''} · ${time}`;
}

export function ChatPanel() {
  const [messages, setMessages] = useState<Message[]>([]);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [providers, setProviders] = useState<AiProvider[]>([]);
  const [provider, setProvider] = useState('');
  const endRef = useRef<HTMLDivElement>(null);

  // Which LLMs the server offers (Groq in the cloud, a local model). Without the list the server default is used.
  useEffect(() => {
    let live = true;
    api.aiProviders()
      .then((res) => {
        const list = Array.isArray(res?.providers) ? res.providers : [];
        if (!live || list.length === 0) return;
        const saved = savedProvider();
        setProviders(list);
        setProvider(list.some((p) => p.name === saved) ? saved : res.default ?? list[0].name);
      })
      .catch(() => { /* older server or no AI service: keep the default */ });
    return () => { live = false; };
  }, []);

  function chooseProvider(name: string) {
    setProvider(name);
    saveProvider(name);
  }

  const chosen = providers.find((p) => p.name === provider);

  async function send(question: string) {
    const q = question.trim();
    if (!q || busy) return;
    // Send only the last few text turns as context (keeps tokens bounded)
    const history: ChatTurn[] = messages
      .filter((m) => !m.error)
      .slice(-6)
      .map(({ role, content }) => ({ role, content }));

    setMessages((m) => [...m, { role: 'user', content: q }]);
    setInput('');
    setBusy(true);
    try {
      const res = await api.chat(q, history, provider || undefined);
      setMessages((m) => [...m, { role: 'assistant', content: res.answer, meta: describe(res, providers) }]);
    } catch (err) {
      const msg = err instanceof ApiError && err.status === 429
        ? 'You are sending questions too quickly. Please wait a moment.'
        : err instanceof Error ? err.message : 'Something went wrong';
      setMessages((m) => [...m, { role: 'assistant', content: msg, error: true }]);
    } finally {
      setBusy(false);
      queueMicrotask(() => endRef.current?.scrollIntoView?.({ behavior: 'smooth' }));
    }
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    void send(input);
  }

  return (
    <section className="chat card" aria-label="AI assistant">
      <div className="chat-head">
        <h2>Ask your data</h2>
        {providers.length > 1 && (
          <label className="chat-model">
            Model
            <select aria-label="AI model" value={provider} disabled={busy}
              onChange={(e) => chooseProvider(e.target.value)}>
              {providers.map((p) => <option key={p.name} value={p.name}>{p.label} · {p.model}</option>)}
            </select>
          </label>
        )}
        {providers.length === 1 && <span className="chat-model muted">{chosen?.label} · {chosen?.model}</span>}
      </div>
      <div className="messages" role="log" aria-live="polite">
        {messages.length === 0 && (
          <div className="suggestions">
            {SUGGESTIONS.map((s) => (
              <button key={s} type="button" className="chip" onClick={() => void send(s)}>{s}</button>
            ))}
          </div>
        )}
        {messages.map((m, i) => (
          <div key={i} className={`msg ${m.role} ${m.error ? 'error' : ''}`} data-testid={`msg-${m.role}`}>
            <p>{m.role === 'assistant' && !m.error ? formatAnswer(m.content) : m.content}</p>
            {m.meta && <p className="msg-meta">{m.meta}</p>}
          </div>
        ))}
        {busy && (
          <div className="msg assistant typing" aria-label="thinking">
            Thinking…{provider === 'local' && ' A local model can take a minute.'}
          </div>
        )}
        <div ref={endRef} />
      </div>
      <form onSubmit={onSubmit} className="composer">
        <input
          aria-label="question"
          placeholder="e.g. Revenue by month for the last 6 months"
          value={input}
          maxLength={1000}
          onChange={(e) => setInput(e.target.value)}
        />
        <button type="submit" disabled={busy || !input.trim()}>Ask</button>
      </form>
    </section>
  );
}
