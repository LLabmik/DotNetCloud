// ─── Vendored deepmerge hardening — Unit Tests ───────────────────────────────
// Guards CVE-2026-93753 / GHSA-gcqx-w48m-w2h4, which affects deepmerge <= 4.3.1.
// The vendored copy must ignore prototype-mutating keys instead of writing them.

import './setup';
import { describe, it, afterEach } from 'node:test';
import assert from 'node:assert/strict';
import deepmerge = require('deepmerge');

describe('vendored deepmerge prototype-poisoning hardening', () => {
  afterEach(() => {
    delete (Object.prototype as Record<string, unknown>)['polluted'];
  });

  it('resolves to the vendored copy, not a registry install', () => {
    const resolved = require.resolve('deepmerge');
    assert.ok(
      resolved.includes('vendor/deepmerge') || resolved.includes('vendor\\deepmerge'),
      `expected the vendored deepmerge, but resolved: ${resolved}`,
    );
  });

  it('ignores a __proto__ key from the source', () => {
    const source = JSON.parse('{"__proto__":{"polluted":"yes"}}') as Record<string, unknown>;

    const merged = deepmerge({}, source);

    assert.equal((Object.prototype as Record<string, unknown>)['polluted'], undefined);
    assert.equal((merged as Record<string, unknown>)['polluted'], undefined);
  });

  it('ignores constructor and prototype keys from the source', () => {
    const source = JSON.parse(
      '{"constructor":{"prototype":{"polluted":"yes"}},"prototype":{"polluted":"yes"}}',
    ) as Record<string, unknown>;

    const merged = deepmerge({}, source);

    assert.equal((Object.prototype as Record<string, unknown>)['polluted'], undefined);
    assert.equal(Object.hasOwn(merged, 'constructor'), false);
    assert.equal(Object.hasOwn(merged, 'prototype'), false);
  });

  it('ignores a __proto__ key present on the target', () => {
    const target = JSON.parse('{"__proto__":{"polluted":"yes"}}') as Record<string, unknown>;

    deepmerge(target, { safe: true });

    assert.equal((Object.prototype as Record<string, unknown>)['polluted'], undefined);
  });

  it('still merges ordinary nested objects', () => {
    const merged = deepmerge(
      { server: { host: 'example.test', port: 443 } },
      { server: { port: 8443 } },
    );

    assert.deepEqual(merged, { server: { host: 'example.test', port: 8443 } });
  });
});

