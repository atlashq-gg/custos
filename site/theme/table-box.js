// A hast plugin of the Sätteri Markdown processor. It wraps each table of a page in a box that
// scrolls on a narrow screen: <div class="table-box">. The table keeps its full width in the box,
// and the box keeps the round corners.

const CLASS = 'table-box';

/** @param {any} node */
const isBox = (node) =>
	node?.type === 'element' && node.tagName === 'div' && [node.properties?.className].flat().includes(CLASS);

export function tableBoxPlugin() {
	return {
		name: 'site-theme-table-box',
		element: [
			{
				filter: ['table'],
				/** @param {any} node @param {any} ctx */
				visit(node, ctx) {
					if (isBox(ctx.parent(node))) return;
					return { type: 'element', tagName: 'div', properties: { className: [CLASS] }, children: [node] };
				},
			},
		],
	};
}
