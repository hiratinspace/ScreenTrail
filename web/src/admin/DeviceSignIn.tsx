import type { Device } from '../api';
import { Time } from './Time';

/** The backend's codes in the owner's words. A code that is not here shows no reason. */
const reasons = new Map([
  ['owner', 'Revoked by the owner.'],
  ['technician_off', 'Revoked when its technician was switched off.'],
  ['idle', 'Signed out because it had not connected for a long time. To use it again, invite its technician again.'],
  ['token_reused', 'Signed out because an older sign-in was used.'],
]);

/** Under a PC's name: the ScreenTrail version last seen, and that it is too old when the backend says so (ST-191). */
export function DeviceVersion({ device }: { device: Device }) {
  if (!device.clientVersion) {
    // Undefined is a backend that does not say; null is a PC that has not said, which matters only while it can.
    return device.clientVersion === null && !device.revokedAt ? <span className="note">Version not reported yet</span> : null;
  }
  return (
    <>
      <span className="note">ScreenTrail {device.clientVersion}</span>
      {device.needsUpdate && (
        <span className="note">
          Needs an update: this server does not accept the version last seen. Install the current one from Download client.
        </span>
      )}
    </>
  );
}

/**
 * Under a PC's status: why it was signed out, and when a sign-in it had already replaced was used
 * (ST-191). That can have an ordinary cause, so it is a quiet line that opens to say what it can be and
 * what to do. The wording holds whatever the deployment does about it, and after it changes its mind.
 */
export function DeviceSignIn({ device }: { device: Device }) {
  const reason = device.revokedAt ? reasons.get(device.revokedReason ?? '') : undefined;
  const seen = device.tokenReuseSeenAt;
  const signedOutForIt = !!device.revokedAt && device.revokedReason === 'token_reused';
  return (
    <>
      {reason && !(seen && signedOutForIt) && <span className="note">{reason}</span>}
      {seen && (
        <details className="note">
          <summary>
            {signedOutForIt ? 'Signed out because an older sign-in was used' : 'An older sign-in was used'} <Time at={seen} />
            <span className="visually-hidden"> ({device.name})</span>
          </summary>
          <p>
            A sign-in that this PC had already replaced was used. It can be this PC, restored from a backup or put back to
            a virtual machine snapshot, or it can be a copy of it.
          </p>
          <p>
            {device.revokedAt
              ? 'This PC is signed out, and so is any copy of it. To use it again, invite its technician again.'
              : 'If you know of a restore, there is nothing to do, and this line stays as a record. If you cannot explain it, choose Revoke, which signs out this PC and any copy of it, then invite its technician again.'}
          </p>
        </details>
      )}
    </>
  );
}
