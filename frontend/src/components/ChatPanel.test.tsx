import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { calls, jsonResponse, mockApi, renderWithProviders, signIn, type Route } from '../test/utils';
import { ChatPanel } from './ChatPanel';

const answer = {
  answer: 'Bengaluru has the most customers (40).',
  sql: ['SELECT * FROM (SELECT city, count(*) FROM customers GROUP BY city) AS _q LIMIT 500'],
  columns: ['city', 'count'],
  rows: [['Bengaluru', 40], ['Mumbai', 40]],
  cached: false,
  latency_ms: 900,
  provider: 'groq',
  model: 'openai/gpt-oss-120b',
};

const twoModels = {
  default: 'groq',
  providers: [
    { name: 'groq', label: 'Groq (cloud)', model: 'openai/gpt-oss-120b' },
    { name: 'local', label: 'Local model', model: 'qwen2.5:7b' },
  ],
};

/** The panel loads the model list on mount, then posts questions. */
function api(chat: Route[2] = answer, providers: Route[2] = twoModels) {
  return mockApi([['GET', '/api/ai/providers', providers], ['POST', '/api/ai/chat', chat]]);
}

const chatBodies = (f: ReturnType<typeof mockApi>) =>
  f.mock.calls.filter(([u]) => String(u) === '/api/ai/chat').map(([, init]) => JSON.parse(String(init!.body)));

async function ask(question: string) {
  await userEvent.type(screen.getByLabelText('question'), question);
  await userEvent.click(screen.getByRole('button', { name: 'Ask' }));
}

afterEach(() => localStorage.removeItem('erp.ai.provider'));

describe('ChatPanel', () => {
  it('sends a question and renders only the answer text', async () => {
    signIn();
    const f = api();
    renderWithProviders(<ChatPanel />);
    await screen.findByLabelText('AI model');

    await ask('Which city has the most customers?');

    expect(await screen.findByText(answer.answer)).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(screen.queryByText(/LIMIT 500/)).not.toBeInTheDocument();
    expect(calls(f)).toEqual(['GET /api/ai/providers', 'POST /api/ai/chat']);
    expect(chatBodies(f)[0]).toEqual({ question: 'Which city has the most customers?', history: [], provider: 'groq' });
  });

  it('sends prior turns as history on follow-up questions', async () => {
    signIn();
    let n = 0;
    const f = api(() => (++n === 1 ? answer : { ...answer, answer: 'Mumbai is second.' }));
    renderWithProviders(<ChatPanel />);

    await ask('Top city?');
    await screen.findByText(answer.answer);
    await ask('And second?');
    await screen.findByText('Mumbai is second.');

    expect(chatBodies(f)[1].history).toEqual([
      { role: 'user', content: 'Top city?' },
      { role: 'assistant', content: answer.answer },
    ]);
  });

  it('renders **bold** markers as bold text', async () => {
    signIn();
    api({ ...answer, answer: 'There are **5** users.' });
    renderWithProviders(<ChatPanel />);
    await ask('how many users?');
    const bold = await screen.findByText('5');
    expect(bold.tagName).toBe('STRONG');
    expect(screen.queryByText(/\*\*/)).not.toBeInTheDocument();
  });

  it('shows a friendly message on 429', async () => {
    signIn();
    api(jsonResponse({ detail: 'Rate limit exceeded' }, 429));
    renderWithProviders(<ChatPanel />);
    await userEvent.click(screen.getByRole('button', { name: /top 5 products/i }));
    await waitFor(() => expect(screen.getByText(/too quickly/i)).toBeInTheDocument());
  });

  it('disables Ask for empty input', () => {
    signIn();
    api();
    renderWithProviders(<ChatPanel />);
    expect(screen.getByRole('button', { name: 'Ask' })).toBeDisabled();
  });

  describe('choosing the model', () => {
    it('offers Groq and the local model, defaulting to the server default', async () => {
      signIn();
      api();
      renderWithProviders(<ChatPanel />);
      const select = await screen.findByLabelText('AI model');
      expect(select).toHaveValue('groq');
      expect(screen.getByRole('option', { name: 'Groq (cloud) · openai/gpt-oss-120b' })).toBeInTheDocument();
      expect(screen.getByRole('option', { name: 'Local model · qwen2.5:7b' })).toBeInTheDocument();
    });

    it('sends the chosen model, remembers it and shows which model answered', async () => {
      signIn();
      const f = api({ ...answer, provider: 'local', model: 'qwen2.5:7b', latency_ms: 12400 });
      renderWithProviders(<ChatPanel />);
      await userEvent.selectOptions(await screen.findByLabelText('AI model'), 'local');

      await ask('Top city?');

      expect(await screen.findByText('qwen2.5:7b (Local model) · 12.4 s')).toBeInTheDocument();
      expect(chatBodies(f)[0].provider).toBe('local');
      expect(localStorage.getItem('erp.ai.provider')).toBe('local');
    });

    it('starts with the model picked last time', async () => {
      signIn();
      localStorage.setItem('erp.ai.provider', 'local');
      api();
      renderWithProviders(<ChatPanel />);
      await waitFor(() => expect(screen.getByLabelText('AI model')).toHaveValue('local'));
    });

    it('ignores a remembered model the server no longer offers', async () => {
      signIn();
      localStorage.setItem('erp.ai.provider', 'gone');
      api();
      renderWithProviders(<ChatPanel />);
      await waitFor(() => expect(screen.getByLabelText('AI model')).toHaveValue('groq'));
    });

    it('marks cached answers', async () => {
      signIn();
      api({ ...answer, cached: true });
      renderWithProviders(<ChatPanel />);
      await screen.findByLabelText('AI model');
      await ask('Top city?');
      expect(await screen.findByText('openai/gpt-oss-120b (Groq (cloud)) · cached')).toBeInTheDocument();
    });

    it('shows the only model as text instead of a picker', async () => {
      signIn();
      api(answer, { default: 'local', providers: [twoModels.providers[1]] });
      renderWithProviders(<ChatPanel />);
      expect(await screen.findByText('Local model · qwen2.5:7b')).toBeInTheDocument();
      expect(screen.queryByLabelText('AI model')).not.toBeInTheDocument();
    });

    it('still works with the server default when the model list cannot be loaded', async () => {
      signIn();
      const f = api(answer, jsonResponse({ title: 'Not found' }, 404));
      renderWithProviders(<ChatPanel />);
      await ask('Top city?');
      expect(await screen.findByText(answer.answer)).toBeInTheDocument();
      expect(screen.queryByLabelText('AI model')).not.toBeInTheDocument();
      expect(chatBodies(f)[0]).toEqual({ question: 'Top city?', history: [] });
    });
  });
});
