import { useEffect, useState, type FormEvent } from 'react';
import type { AdminApi, Policy, PolicyChange } from '../api';
import { ErrorBanner } from './ErrorBanner';
import { messageOf } from './format';
import { enteredMinutes, incrementMax, incrementValid, minimumMax, minimumProblem } from './timeEntries';

/** The longest wait a PC takes, as the backend checks it (Policies.SendHoldMax). */
const sendHoldMax = 120;

interface Props {
  api: AdminApi;
}

/**
 * The policy editor (Spec §5 S9): the fields the tenant policy has today. The client enforces every one
 * of them (INV-11); capturing every window is opt-in and confirmed (INV-5).
 */
export function PolicyPage({ api }: Props) {
  const [saved, setSaved] = useState<Policy>();
  const [draft, setDraft] = useState<PolicyChange>();
  const [error, setError] = useState<string>();
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let live = true;
    api
      .policy()
      .then((policy) => {
        if (live) {
          setSaved(policy);
          setDraft(changeFrom(policy));
        }
      })
      .catch((e: unknown) => live && setError(messageOf(e)));
    return () => {
      live = false;
    };
  }, [api]);

  if (!draft || !saved) {
    return error ? <ErrorBanner message={error} /> : <p role="status">Loading the policy</p>;
  }

  const turningOnAllWindows = draft.captureAllWindows && !saved.captureAllWindows;
  const retentionValid = Number.isInteger(draft.retentionDays) && draft.retentionDays >= 1 && draft.retentionDays <= 365;
  const hoursValid = Number.isInteger(draft.updateCheckHours) && draft.updateCheckHours >= 0 && draft.updateCheckHours <= 168;
  const stepValid = incrementValid(draft.timeIncrementMinutes);
  const shortestProblem = minimumProblem(draft.timeMinimumMinutes, draft.timeIncrementMinutes);
  const holdValid = Number.isInteger(draft.sendHoldSeconds) && draft.sendHoldSeconds >= 0 && draft.sendHoldSeconds <= sendHoldMax;
  const entered = (active: number) => enteredMinutes(active, draft.timeIncrementMinutes, draft.timeMinimumMinutes);

  function set<K extends keyof PolicyChange>(key: K, value: PolicyChange[K]) {
    setDraft((d) => (d ? { ...d, [key]: value } : d));
    setStatus('');
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    const fieldsValid = retentionValid && hoursValid && stepValid && !shortestProblem && holdValid;
    if (!draft || !fieldsValid || (turningOnAllWindows && !draft.confirmAllWindows)) {
      setError('Fix the fields marked below, then save again.');
      return;
    }
    setBusy(true);
    setError(undefined);
    try {
      const policy = await api.setPolicy(draft);
      setSaved(policy);
      setDraft(changeFrom(policy));
      setStatus(`Policy saved as version ${policy.version}. Devices pick it up within the hour.`);
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="stack" onSubmit={(e) => void submit(e)} noValidate>
      <p className="secondary">
        Current version <code>{saved.version === 'default' ? 'default (never set)' : saved.version}</code>. Locked
        settings show on each PC as "Set by your ScreenTrail owner" and cannot be changed there.
      </p>

      <fieldset className="card">
        <legend className="section-title">Retention</legend>
        <div className="field">
          <label htmlFor="retention">Keep raw session data for (days)</label>
          <input
            id="retention"
            type="number"
            inputMode="numeric"
            min={1}
            max={365}
            step={1}
            className="short"
            value={Number.isNaN(draft.retentionDays) ? '' : draft.retentionDays}
            aria-invalid={!retentionValid}
            aria-describedby="retention-hint"
            onChange={(e) => set('retentionDays', e.target.valueAsNumber)}
          />
          <p id="retention-hint" className={retentionValid ? 'hint' : 'field-error'}>
            {retentionValid
              ? 'Screenshots, transcript and events are deleted from each PC after this many days. 1 to 365.'
              : 'Enter a whole number of days from 1 to 365.'}
          </p>
        </div>
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Local-only</legend>
        <Check
          id="local-only"
          label="Local-only: drafts are made on the PC and nothing is sent to ScreenTrail's servers"
          hint="Publishing to your PSA and documentation still works when a technician clicks Publish."
          checked={draft.localOnly}
          onChange={(v) => set('localOnly', v)}
        />
        <Check
          id="local-only-locked"
          label="Lock this setting so technicians cannot change it"
          checked={draft.localOnlyLocked}
          onChange={(v) => set('localOnlyLocked', v)}
        />
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Wait before sending</legend>
        <div className="field">
          <label htmlFor="send-hold">Shortest wait before a session is sent for drafting (seconds)</label>
          <input
            id="send-hold"
            type="number"
            inputMode="numeric"
            min={0}
            max={sendHoldMax}
            step={1}
            className="short"
            value={Number.isNaN(draft.sendHoldSeconds) ? '' : draft.sendHoldSeconds}
            aria-invalid={!holdValid}
            aria-describedby="send-hold-hint"
            onChange={(e) => set('sendHoldSeconds', e.target.valueAsNumber)}
          />
          <p id="send-hold-hint" className={holdValid ? 'hint' : 'field-error'}>
            {holdValid
              ? `While a session waits, its technician can discard it and nothing is sent. 0 to ${sendHoldMax}, and 0 for no shortest wait.`
              : `Enter a whole number of seconds from 0 to ${sendHoldMax}.`}
          </p>
        </div>
        <p className="hint">
          Technicians can choose a longer wait on their own PC, not a shorter one. They can still press Send now to end
          the wait for one session. A wait already running keeps its length.
        </p>
        {saved.version === 'default' && (
          <p className="hint">This applies once the policy is saved. Until then each technician's own wait applies.</p>
        )}
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Masking</legend>
        <p className="hint">
          A rule ticked here is on for every technician, and they cannot switch it off. Unticking a rule turns nothing
          off: it leaves the choice to each technician, who can always mask more.
        </p>
        <Check
          id="mask-emails"
          label="Always mask email addresses"
          hint="Unticked, email addresses are masked only for technicians who switch that on. Ticked, contacts' addresses are missing from screenshots, transcripts and drafts too."
          checked={draft.redactEmailsRequired}
          onChange={(v) => set('redactEmailsRequired', v)}
        />
        <div className="checks" role="group" aria-label="On in every installed copy" aria-describedby="mask-installed-hint">
          <p id="mask-installed-hint" className="hint">
            Installed copies of ScreenTrail always mask these four, whatever is ticked here. The ticks matter only for
            development copies.
          </p>
          <Check
            id="mask-ssn"
            label="Always mask social security numbers"
            checked={draft.redactSsnRequired}
            onChange={(v) => set('redactSsnRequired', v)}
          />
          <Check
            id="mask-cards"
            label="Always mask card numbers"
            checked={draft.redactCardsRequired}
            onChange={(v) => set('redactCardsRequired', v)}
          />
          <Check
            id="mask-api-keys"
            label="Always mask API keys, tokens and private keys"
            checked={draft.redactApiKeysRequired}
            onChange={(v) => set('redactApiKeysRequired', v)}
          />
          <Check
            id="mask-passwords"
            label="Always mask passwords, when said or typed after a cue"
            checked={draft.redactPasswordsRequired}
            onChange={(v) => set('redactPasswordsRequired', v)}
          />
        </div>
        <p className="hint">
          If a PC gets a change while it records a session, more masking starts right away, and less masking waits until
          that session has ended. Screenshots and transcripts already saved are not changed.
        </p>
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Capture scope</legend>
        <div className="radio">
          <input
            id="scope-remote"
            type="radio"
            name="scope"
            checked={!draft.captureAllWindows}
            onChange={() => {
              set('captureAllWindows', false);
              set('confirmAllWindows', false);
            }}
          />
          <label htmlFor="scope-remote">Remote-support windows and the admin-tool allowlist (recommended)</label>
        </div>
        <div className="radio">
          <input
            id="scope-all"
            type="radio"
            name="scope"
            checked={draft.captureAllWindows}
            onChange={() => set('captureAllWindows', true)}
          />
          <label htmlFor="scope-all">Every window during a session</label>
        </div>
        {turningOnAllWindows && (
          <div className="banner warning">
            <Check
              id="confirm-all-windows"
              label="I understand that every window on a technician's screen can be captured during a session"
              checked={draft.confirmAllWindows}
              invalid={!draft.confirmAllWindows}
              hint="Password fields, excluded apps and elevated windows are still never captured."
              onChange={(v) => set('confirmAllWindows', v)}
            />
          </div>
        )}
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Time entries</legend>
        <div className="field">
          <label htmlFor="time-increment">Round time entries up to a multiple of (minutes)</label>
          <input
            id="time-increment"
            type="number"
            inputMode="numeric"
            min={1}
            max={incrementMax}
            step={1}
            className="short"
            value={Number.isNaN(draft.timeIncrementMinutes) ? '' : draft.timeIncrementMinutes}
            aria-invalid={!stepValid}
            aria-describedby="time-increment-hint"
            onChange={(e) => set('timeIncrementMinutes', e.target.valueAsNumber)}
          />
          <p id="time-increment-hint" className={stepValid ? 'hint' : 'field-error'}>
            {stepValid
              ? `15 bills by the quarter hour, 6 by the tenth of an hour. 1 to ${incrementMax}.`
              : `Enter a whole number of minutes from 1 to ${incrementMax}.`}
          </p>
        </div>
        <div className="field">
          <label htmlFor="time-minimum">Shortest time entry (minutes)</label>
          <input
            id="time-minimum"
            type="number"
            inputMode="numeric"
            min={0}
            max={minimumMax}
            step={1}
            className="short"
            value={Number.isNaN(draft.timeMinimumMinutes) ? '' : draft.timeMinimumMinutes}
            aria-invalid={!!shortestProblem}
            aria-describedby="time-minimum-hint"
            onChange={(e) => set('timeMinimumMinutes', e.target.valueAsNumber)}
          />
          <p id="time-minimum-hint" className={shortestProblem ? 'field-error' : 'hint'}>
            {shortestProblem ?? `0 for no minimum. Otherwise a multiple of the number above, up to ${minimumMax}.`}
          </p>
        </div>
        <p aria-live="polite">
          {stepValid &&
            !shortestProblem &&
            `A 7-minute session is entered as ${entered(7)} minutes, and a 40-minute session as ${entered(40)} minutes.`}
        </p>
        <p className="hint">
          Technicians see these minutes in Review and can change them before publishing. A note already open keeps its
          minutes.
        </p>
      </fieldset>

      <fieldset className="card">
        <legend className="section-title">Updates</legend>
        <div className="field">
          <label htmlFor="channel">Update channel</label>
          <select
            id="channel"
            className="short"
            value={draft.updateChannel}
            onChange={(e) => set('updateChannel', e.target.value === 'pilot' ? 'pilot' : 'stable')}
          >
            <option value="stable">Stable</option>
            <option value="pilot">Pilot (early builds)</option>
          </select>
        </div>
        <Check
          id="channel-locked"
          label="Lock the channel so technicians cannot change it"
          checked={draft.updateChannelLocked}
          onChange={(v) => set('updateChannelLocked', v)}
        />
        <div className="field">
          <label htmlFor="update-hours">Check for updates every (hours)</label>
          <input
            id="update-hours"
            type="number"
            inputMode="numeric"
            min={0}
            max={168}
            step={1}
            className="short"
            value={Number.isNaN(draft.updateCheckHours) ? '' : draft.updateCheckHours}
            aria-invalid={!hoursValid}
            aria-describedby="update-hours-hint"
            onChange={(e) => set('updateCheckHours', e.target.valueAsNumber)}
          />
          <p id="update-hours-hint" className={hoursValid ? 'hint' : 'field-error'}>
            {hoursValid ? '0 turns update checks off. Up to 168 (a week).' : 'Enter a whole number of hours from 0 to 168.'}
          </p>
        </div>
        <Check
          id="updates-local-only"
          label="Allow update checks while local-only is on and locked here"
          hint="A local-only a technician turned on themselves still lets no update check out."
          checked={draft.updateChecksUnderLocalOnly}
          onChange={(v) => set('updateChecksUnderLocalOnly', v)}
        />
      </fieldset>

      <p className="hint">
        Exclusion defaults, custom masking patterns and telemetry are not policy fields yet. They are set on each PC for now.
      </p>

      {error && <ErrorBanner message={error} />}
      <div className="actions">
        <button type="submit" className="button primary" disabled={busy}>
          {busy ? 'Saving policy' : 'Save policy'}
        </button>
        <p role="status" className="secondary">
          {status}
        </p>
      </div>
    </form>
  );
}

function changeFrom(policy: Policy): PolicyChange {
  return {
    retentionDays: policy.retentionDays,
    localOnly: policy.localOnly,
    localOnlyLocked: policy.localOnlyLocked,
    captureAllWindows: policy.captureAllWindows,
    updateChannel: policy.updateChannel,
    updateChannelLocked: policy.updateChannelLocked,
    updateCheckHours: policy.updateCheckHours,
    updateChecksUnderLocalOnly: policy.updateChecksUnderLocalOnly,
    timeIncrementMinutes: policy.timeIncrementMinutes,
    timeMinimumMinutes: policy.timeMinimumMinutes,
    sendHoldSeconds: policy.sendHoldSeconds,
    redactSsnRequired: policy.redactSsnRequired,
    redactCardsRequired: policy.redactCardsRequired,
    redactApiKeysRequired: policy.redactApiKeysRequired,
    redactPasswordsRequired: policy.redactPasswordsRequired,
    redactEmailsRequired: policy.redactEmailsRequired,
    confirmAllWindows: false,
  };
}

function Check({
  id,
  label,
  hint,
  checked,
  invalid,
  onChange,
}: {
  id: string;
  label: string;
  hint?: string;
  checked: boolean;
  invalid?: boolean;
  onChange: (value: boolean) => void;
}) {
  return (
    <div className="check">
      <input
        id={id}
        type="checkbox"
        checked={checked}
        aria-invalid={invalid || undefined}
        aria-describedby={hint ? `${id}-hint` : undefined}
        onChange={(e) => onChange(e.target.checked)}
      />
      <div>
        <label htmlFor={id}>{label}</label>
        {hint && (
          <p id={`${id}-hint`} className="hint">
            {hint}
          </p>
        )}
      </div>
    </div>
  );
}
