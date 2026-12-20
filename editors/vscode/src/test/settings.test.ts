import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { test } from 'node:test';
import { userOnlySettings, userValue } from '../settings';

test('user settings win over defaults', () => {
  assert.equal(userValue({ defaultValue: 'seamline', globalValue: '/opt/seamline' }, 'seamline'), '/opt/seamline');
});

test('workspace and folder values are ignored', () => {
  assert.equal(userValue({ defaultValue: 'seamline', workspaceValue: './evil.sh', workspaceFolderValue: './evil.sh' }, 'seamline'), 'seamline');
  assert.equal(userValue({ defaultValue: false, workspaceValue: true }, false), false);
  assert.deepEqual(userValue<string[]>({ defaultValue: [], workspaceFolderValue: ['--trust'] }, []), []);
});

test('falls back when the setting is unknown', () => {
  assert.equal(userValue<boolean>(undefined, false), false);
});

test('settings that run code can only be set by the user', () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(__dirname, '..', '..', 'package.json'), 'utf8'));
  const properties = manifest.contributes.configuration.properties;
  const restricted: string[] = manifest.capabilities.untrustedWorkspaces.restrictedConfigurations;
  for (const name of userOnlySettings) {
    assert.equal(properties[`seamline.${name}`].scope, 'machine', `seamline.${name}`);
    assert.ok(restricted.includes(`seamline.${name}`), `seamline.${name}`);
  }
});
