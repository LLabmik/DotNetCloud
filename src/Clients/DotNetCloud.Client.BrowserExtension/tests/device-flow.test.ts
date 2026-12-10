// ─── Device Flow — Unit Tests ────────────────────────────────────────────────

import './setup';
import { describe, it, beforeEach, afterEach, mock } from 'node:test';
import assert from 'node:assert/strict';
import { initiateDeviceFlow, pollForToken } from '../src/auth/device-flow';
import { type DeviceFlowState } from '../src/api/types';
import { setMockFetchResponses, resetMockFetch, getLastFetchCall } from './setup';
import { TokenManager } from '../src/auth/token-manager';

const SERVER_URL = 'https://mint22:5443';
const DEVICE_CODE = 'dc-abc123';
const USER_CODE = 'XYZ-123';
const VERIFICATION_URI = 'https://mint22:5443/connect/device';

/** Let queued microtasks (mocked fetch / storage continuations) run to completion. */
async function drainMicrotasks(): Promise<void> {
  for (let i = 0; i < 25; i++) {
    await Promise.resolve();
  }
}

/** Advance the fake clock, then let the work the fired timers released finish. */
async function advanceTimers(ms: number): Promise<void> {
  mock.timers.tick(ms);
  await drainMicrotasks();
}

function makeDeviceFlowResponse(): Record<string, unknown> {
  return {
    device_code: DEVICE_CODE,
    user_code: USER_CODE,
    verification_uri: VERIFICATION_URI,
    expires_in: 300,
    interval: 5,
  };
}

function makeTokenResponse(overrides?: Partial<Record<string, unknown>>): Record<string, unknown> {
  return {
    access_token: 'at-test123',
    refresh_token: 'rt-test456',
    expires_in: 3600,
    token_type: 'Bearer',
    ...overrides,
  };
}

describe('initiateDeviceFlow', () => {
  beforeEach(() => {
    resetMockFetch();
  });

  it('sends POST to /connect/device with correct body', async () => {
    setMockFetchResponses([
      {
        ok: true,
        status: 200,
        json: makeDeviceFlowResponse(),
      },
    ]);

    const result = await initiateDeviceFlow(SERVER_URL);

    const lastCall = getLastFetchCall();
    assert.notEqual(lastCall, undefined);
    assert.ok(lastCall!.url.includes('/connect/device'));
    assert.ok(lastCall!.body!.includes('client_id=dotnetcloud-browser-extension'));
    assert.ok(lastCall!.body!.includes('scope=openid'));
    // URLSearchParams encodes colon as %3A
    assert.ok(lastCall!.body!.includes('bookmarks%3Aread'));
    assert.ok(lastCall!.body!.includes('bookmarks%3Awrite'));

    assert.equal(result.deviceCode, DEVICE_CODE);
    assert.equal(result.userCode, USER_CODE);
    assert.equal(result.verificationUri, VERIFICATION_URI);
    assert.equal(result.expiresIn, 300);
    assert.equal(result.interval, 5);
  });

  it('strips trailing slash from server URL', async () => {
    setMockFetchResponses([
      {
        ok: true,
        status: 200,
        json: makeDeviceFlowResponse(),
      },
    ]);

    const result = await initiateDeviceFlow('https://mint22:5443/');
    assert.equal(result.deviceCode, DEVICE_CODE);
  });

  it('throws on non-ok response', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        statusText: 'Bad Request',
        json: { error: 'invalid_request' },
      },
    ]);

    await assert.rejects(
      initiateDeviceFlow(SERVER_URL),
      new Error('Device authorization failed: 400 Bad Request'),
    );
  });
});

describe('pollForToken', () => {
  beforeEach(() => {
    resetMockFetch();
    mock.timers.enable({ apis: ['setTimeout', 'Date'] });
  });

  afterEach(() => {
    mock.timers.reset();
  });

  const state: DeviceFlowState = {
    deviceCode: DEVICE_CODE,
    userCode: USER_CODE,
    verificationUri: VERIFICATION_URI,
    expiresIn: 300,
    interval: 0.01, // Very short interval for fast tests
  };

  it('polls and resolves on successful authorization', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        json: { error: 'authorization_pending' },
      },
      {
        ok: true,
        status: 200,
        json: makeTokenResponse(),
      },
    ]);

    const pollPromise = pollForToken(SERVER_URL, state);

    // Advance past first poll (authorization_pending)
    await advanceTimers(15);
    // Advance past second poll (success)
    await advanceTimers(15);

    const tokenSet = await pollPromise;

    assert.equal(tokenSet.accessToken, 'at-test123');
    assert.equal(tokenSet.refreshToken, 'rt-test456');
    assert.equal(tokenSet.serverUrl, 'https://mint22:5443');
    assert.equal(typeof tokenSet.expiresAt, 'number');
    assert.ok(tokenSet.expiresAt > Date.now());

    // Verify token was stored
    const storedTokens = await TokenManager.getTokens();
    assert.equal(storedTokens?.accessToken, 'at-test123');
  });

  it('handles slow_down by increasing interval', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        json: { error: 'slow_down' },
      },
      {
        ok: true,
        status: 200,
        json: makeTokenResponse(),
      },
    ]);

    const pollPromise = pollForToken(SERVER_URL, state);

    // First poll: slow_down (interval 0.01 + 5 = 5.01s)
    await advanceTimers(15);
    // Second poll: success (now at increased interval ~5.01s)
    await advanceTimers(5020);

    const tokenSet = await pollPromise;
    assert.equal(tokenSet.accessToken, 'at-test123');
  });

  it('throws on access_denied', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        json: { error: 'access_denied' },
      },
    ]);

    // Use a very short interval so the poll fires quickly
    const fastState: DeviceFlowState = { ...state, interval: 0.001 };
    const pollPromise = pollForToken(SERVER_URL, fastState);
    await advanceTimers(10);

    await assert.rejects(pollPromise, /access_denied/);
  });

  it('throws on expired_token', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        json: { error: 'expired_token' },
      },
    ]);

    const fastState: DeviceFlowState = { ...state, interval: 0.001 };
    const pollPromise = pollForToken(SERVER_URL, fastState);
    await advanceTimers(10);

    await assert.rejects(pollPromise, /expired_token/);
  });

  it('throws on unknown error', async () => {
    setMockFetchResponses([
      {
        ok: false,
        status: 400,
        json: { error: 'invalid_grant' },
      },
    ]);

    const fastState: DeviceFlowState = { ...state, interval: 0.001 };
    const pollPromise = pollForToken(SERVER_URL, fastState);
    await advanceTimers(10);

    await assert.rejects(pollPromise, /token_poll_error/);
  });

  it('respects AbortSignal', async () => {
    const abortController = new AbortController();

    const pollPromise = pollForToken(SERVER_URL, state, abortController.signal);
    const rejection = assert.rejects(pollPromise, /Polling aborted/);

    // Abort before first poll fires
    abortController.abort();

    await rejection;
  });

  it('throws when deadline is exceeded', async () => {
    // Deadline is 100ms, interval is 20ms.
    // Each poll cycle: sleep(20ms) → fetch → loop. Deadline fires after ~5 cycles.
    const pendingResponse = { ok: false, status: 400, json: { error: 'authorization_pending' } };
    setMockFetchResponses(Array(10).fill(pendingResponse));

    const expiredState: DeviceFlowState = {
      deviceCode: DEVICE_CODE,
      userCode: USER_CODE,
      verificationUri: VERIFICATION_URI,
      expiresIn: 0.1,  // 100ms expiry — deadline fires after ~5 polls (100/20)
      interval: 0.02,   // 20ms poll interval
    };

    const pollPromise = pollForToken(SERVER_URL, expiredState);
    const rejection = assert.rejects(pollPromise, /expired_token/);

    // Set up enough authorization_pending responses to keep polling until deadline fires
    for (let i = 0; i < 6; i++) {
      await advanceTimers(20);
    }

    await rejection;
  });
});
