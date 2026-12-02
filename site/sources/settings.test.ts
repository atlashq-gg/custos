import assert from 'node:assert/strict';
import { test } from 'node:test';
import { settings, settingsTable } from './settings.ts';

const toml = `# The URL of the service.
# Default: "https://example.com".
service_url = "https://example.com"

# Optional. The Steam folder.
# steam_root = "/home/user/.local/share/Steam"

# Optional. The overlay.
[overlay]
# Default: true. With false, the app shows notifications.
enabled = true
# The colors of the text, as "#rrggbb".
# Defaults: "#00ff41" (green), and "#ff4141" (red).
text_color = "#00ff41"
error_color = "#ff4141"
`;

test('each key with its default and its effect', () => {
	assert.deepEqual(settings(toml), [
		{ key: 'service_url', value: '"https://example.com"', effect: 'The URL of the service.' },
		{ key: 'steam_root', value: undefined, effect: 'Optional. The Steam folder.' },
		{ key: 'overlay.enabled', value: 'true', effect: 'With false, the app shows notifications.' },
		{
			key: 'overlay.text_color',
			value: '"#00ff41"',
			effect: 'The colors of the text, as "#rrggbb".',
		},
		{
			key: 'overlay.error_color',
			value: '"#ff4141"',
			effect: 'The colors of the text, as "#rrggbb".',
		},
	]);
});

test('an optional key takes the default of its comment', () => {
	assert.deepEqual(settings('# The key. Default: 5.\n# limit = 10'), [
		{ key: 'limit', value: '5', effect: 'The key.' },
	]);
});

test('the table of the keys', () => {
	const t = (key: string) => key.replace('sources.settings.', '');
	assert.equal(
		settingsTable(settings(toml).slice(1, 2), t),
		'| key | default | effect |\n| --- | --- | --- |\n' +
			'| `steam_root` | none | Optional. The Steam folder. |'
	);
});
