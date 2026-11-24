import React, { useState } from 'react';
import { createRoot } from 'react-dom/client';
import Keycloak from 'keycloak-js';
import './style.css';

const identity = new Keycloak({
  url: import.meta.env.VITE_OIDC_URL || 'http://localhost:8180',
  realm: 'healthcare',
  clientId: 'healthcare-portal'
});

const phases = {
  access: {
    title: 'Patient access',
    role: 'access',
    actions: [['register', 'Register patient', 'SYN-DEMO'], ['schedule', 'Schedule appointment', 'date'],
      ['coverage', 'Record coverage', 'SYN-STANDARD'], ['verify', 'Verify eligibility'], ['authorize', 'Request authorization']]
  },
  clinical: {
    title: 'Clinical encounter',
    role: 'clinical',
    actions: [['encounter', 'Open encounter'], ['condition', 'Record diagnosis', 'Synthetic diagnosis'],
      ['observation', 'Add observation', 'Synthetic observation'], ['procedure', 'Record procedure', 'Synthetic procedure'],
      ['medication', 'Add medication request', 'Synthetic medication'], ['note', 'Add clinical note', 'Synthetic note'],
      ['complete', 'Complete encounter']]
  },
  revenue: {
    title: 'Revenue cycle',
    role: 'billing',
    actions: [['code', 'Assign code', 'SYN-002'], ['charge', 'Capture charge', 'amount'],
      ['draft', 'Draft claim'], ['validate', 'Validate claim'], ['submit', 'Submit claim'],
      ['acknowledge', 'Get clearinghouse acknowledgment'], ['adjudicate', 'Get payer decision'],
      ['advise', 'Request advisory review'], ['approve', 'Approve advice'], ['decline', 'Decline advice'],
      ['correct', 'Correct claim', 'SYN-001'], ['appeal', 'Open appeal', 'Synthetic supporting note'],
      ['reconsider', 'Reconsider appeal'], ['remit', 'Receive remittance'], ['post', 'Post payment'], ['reconcile', 'Reconcile ledger']]
  }
};

function App() {
  const roles = identity.tokenParsed?.roles ?? [];
  const available = Object.keys(phases).filter(key => roles.includes(phases[key].role));
  const [phase, setPhase] = useState(available[0]);
  const [id, setId] = useState(sessionStorage.getItem('case') || crypto.randomUUID());
  const [action, setAction] = useState('');
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  const [error, setError] = useState('');
  const [pending, setPending] = useState(null);
  const actions = phases[phase]?.actions.filter(([key]) => !['approve', 'decline'].includes(key) || roles.includes('reviewer')) ?? [];
  const parameter = actions.find(([key]) => key === action)?.[2];
  const method = action ? 'POST' : 'GET';

  async function send(event) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      await identity.updateToken(30);
      const url = `/api/${phase}/cases/${encodeURIComponent(id.trim())}${action ? '/' + action : ''}`;
      const body = JSON.stringify(parameter === 'amount' ? { amount: Number(input) } :
        parameter === 'date' ? { when: new Date(input).toISOString() } : parameter ? { value: input } : {});
      const fingerprint = JSON.stringify([url, body]);
      const key = pending?.fingerprint === fingerprint ? pending.key : crypto.randomUUID();
      setPending({ fingerprint, key });
      const headers = { Authorization: 'Bearer ' + identity.token };
      if (action) Object.assign(headers, { 'Idempotency-Key': key, 'Content-Type': 'application/json' });
      const response = await fetch(url, { method, headers, body: action ? body : undefined });
      const data = await response.json().catch(() => null);
      if (!response.ok) throw new Error(data?.error || data?.detail || `Request failed (${response.status})`);
      sessionStorage.setItem('case', id);
      setResult(data);
      setPending(null);
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy(false);
    }
  }

  return <main>
    <header><div><p className="eyebrow">SYNTHETIC DEMO</p><h1>Healthcare Workbench</h1></div>
      <button className="secondary" onClick={() => identity.logout()}>Sign out</button></header>
    <nav aria-label="Workflow phase">{available.map(key => <button key={key} aria-pressed={phase === key}
      onClick={() => { setPhase(key); setAction(''); setInput(''); setResult(null); }}>{phases[key].title}</button>)}</nav>
    {phase ? <form onSubmit={send}>
      <label>Case ID<input required value={id} onChange={event => { setId(event.target.value); setResult(null); }} /></label>
      <button type="button" className="secondary" onClick={() => { setId(crypto.randomUUID()); setResult(null); }}>New case ID</button>
      <label>Action<select value={action} onChange={event => {
        const key = event.target.value;
        setAction(key);
        const example = actions.find(([name]) => name === key)?.[2];
        setInput(example === 'amount' ? '100' : example === 'date' ? '' : example || '');
      }}><option value="">View current case</option>
      {actions.map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select></label>
      {parameter && <label>{parameter === 'amount' ? 'Charge amount in USD' : parameter === 'date' ? 'Appointment time' : 'Synthetic value'}
        <input required type={parameter === 'amount' ? 'number' : parameter === 'date' ? 'datetime-local' : 'text'}
          step={parameter === 'amount' ? '0.01' : undefined} value={input} onChange={event => setInput(event.target.value)} /></label>}
      <button disabled={busy} type="submit">{busy ? 'Working…' : action ? 'Apply action' : 'Load case'}</button>
    </form> : <p>Your account has no workflow roles.</p>}
    {error && <p role="alert">{error}</p>}
    {result && <section aria-label="Case result"><h2>{result.journey.state}</h2><p>Revision {result.revision}</p>
      {result.journey.advisory && <p><strong>{result.journey.advisory.kind}</strong> · {result.journey.advisory.status}<br />{result.journey.advisory.finding}</p>}
      <details><summary>Case details</summary><pre>{JSON.stringify(result, null, 2)}</pre></details></section>}
  </main>;
}

const root = createRoot(document.getElementById('root'));
identity.init({ onLoad: 'login-required', checkLoginIframe: false, pkceMethod: 'S256' })
  .then(() => root.render(<App />))
  .catch(() => root.render(<main><h1>Healthcare Workbench</h1><p role="alert">Identity service unavailable. Reload once it is running.</p></main>));
