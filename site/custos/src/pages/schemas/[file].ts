// Each JSON Schema of spec/schemas/ as a file at a stable address: /schemas/<file>.
import type { APIRoute, GetStaticPaths } from 'astro';

const schemas = import.meta.glob<string>('../../../../../spec/schemas/*.json', {
	query: '?raw',
	import: 'default',
	eager: true,
});

export const getStaticPaths = (() =>
	Object.entries(schemas).map(([path, text]) => ({
		params: { file: path.slice(path.lastIndexOf('/') + 1) },
		props: { text },
	}))) satisfies GetStaticPaths;

export const GET: APIRoute = ({ props }) =>
	new Response(props.text as string, { headers: { 'Content-Type': 'application/schema+json' } });
