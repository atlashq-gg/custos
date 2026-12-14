// A small reader of C# declarations: the classes, the methods, the parameters, the constants, and
// the attributes of each. It is not a full C# parser. It reads enough to find the slash commands
// of NetCord, which the code declares with attributes.

export interface Token {
	kind: 'name' | 'string' | 'number' | 'char' | 'symbol';
	text: string;
}

/** An argument of an attribute: positional, or named (`Name = value`). */
export interface Argument {
	name?: string;
	tokens: Token[];
}

export interface Attribute {
	/** The name without the generic arguments, for example `RequireUserPermissions`. */
	name: string;
	args: Argument[];
}

export interface Parameter {
	name: string;
	attributes: Attribute[];
	/** A parameter with a default value is optional. */
	optional: boolean;
}

export interface Method {
	attributes: Attribute[];
	parameters: Parameter[];
}

export interface Class {
	name: string;
	attributes: Attribute[];
	/** The names of the classes that hold this class, the outermost first. */
	outer: string[];
	methods: Method[];
	/** The constants of the class: `const string Name = "value";`. */
	constants: Record<string, Token[]>;
}

/** The start of a string literal: `"`, `@"`, `$"`, `$@"`, `@$"`, or `$$"`. */
const STRING = /^(\$*@?|@\$*)"/;

/** Splits C# code into tokens, without comments, preprocessor lines, and white space. */
export function tokenize(code: string): Token[] {
	const tokens: Token[] = [];
	let i = 0;

	// Reads a string literal from its first quote. Returns the index after its end.
	const readString = (from: number, verbatim: boolean, interpolated: boolean): number => {
		let quotes = 0;
		while (code[from + quotes] === '"') quotes++;
		if (quotes >= 3) {
			const close = code.indexOf('"'.repeat(quotes), from + quotes);
			return (close === -1 ? code.length : close) + quotes;
		}
		let j = from + 1;
		while (j < code.length) {
			const c = code[j]!;
			if (c === '\\' && !verbatim) j += 2;
			else if (c === '"' && verbatim && code[j + 1] === '"') j += 2;
			else if (c === '"') return j + 1;
			else if (interpolated && c === '{' && code[j + 1] === '{') j += 2;
			else if (interpolated && c === '{') j = skipHole(j + 1);
			else j++;
		}
		return j;
	};

	// Skips an interpolation hole, which can hold strings and braces. Returns the index after it.
	const skipHole = (from: number): number => {
		let depth = 1;
		let j = from;
		while (j < code.length && depth > 0) {
			const prefix = STRING.exec(code.slice(j, j + 4));
			if (prefix) {
				const quote = j + prefix[0].length - 1;
				j = readString(quote, prefix[0].includes('@'), prefix[0].includes('$'));
				continue;
			}
			if (code[j] === '{') depth++;
			else if (code[j] === '}') depth--;
			j++;
		}
		return j;
	};

	// The index after the next `text` from `from`, or the end of the code.
	const after = (text: string, from: number): number => {
		const at = code.indexOf(text, from);
		return at === -1 ? code.length : at + text.length;
	};

	while (i < code.length) {
		const c = code[i]!;
		const rest = code.slice(i, i + 4);
		if (/\s/.test(c)) i++;
		else if (rest.startsWith('//')) i = after('\n', i);
		else if (rest.startsWith('/*')) i = after('*/', i + 2);
		else if (c === '#' && /(^|\n)[ \t]*$/.test(code.slice(0, i))) i = after('\n', i);
		else if (STRING.test(rest)) {
			const prefix = STRING.exec(rest)![0];
			const to = readString(i + prefix.length - 1, prefix.includes('@'), prefix.includes('$'));
			tokens.push({ kind: 'string', text: code.slice(i, to) });
			i = to;
		} else if (c === "'") {
			let j = i + 1;
			while (j < code.length && code[j] !== "'") j += code[j] === '\\' ? 2 : 1;
			tokens.push({ kind: 'char', text: code.slice(i, j + 1) });
			i = j + 1;
		} else if (/[A-Za-z_@]/.test(c)) {
			const text = /^@?[A-Za-z_][A-Za-z0-9_]*/.exec(code.slice(i))![0];
			tokens.push({ kind: 'name', text });
			i += text.length;
		} else if (/[0-9]/.test(c)) {
			const text = /^[0-9][0-9A-Za-z_.]*/.exec(code.slice(i))![0];
			tokens.push({ kind: 'number', text });
			i += text.length;
		} else {
			tokens.push({ kind: 'symbol', text: c });
			i++;
		}
	}
	return tokens;
}

/** The value of a plain string literal, or `undefined` for another token. */
export function stringValue(token: Token): string | undefined {
	if (token.kind !== 'string' || !token.text.startsWith('"') || token.text.startsWith('"""')) {
		return undefined;
	}
	return token.text
		.slice(1, -1)
		.replace(/\\(.)/g, (_, c: string) => ({ n: '\n', t: '\t' })[c] ?? c);
}

const OPEN: Record<string, string> = { '(': ')', '[': ']', '{': '}', '<': '>' };

/** The index of the token that closes the bracket at `from`. */
function closing(tokens: Token[], from: number): number {
	const open = tokens[from]!.text;
	const close = OPEN[open]!;
	let depth = 0;
	for (let i = from; i < tokens.length; i++) {
		const text = tokens[i]!.text;
		if (tokens[i]!.kind !== 'symbol') continue;
		if (text === open) depth++;
		else if (text === close && --depth === 0) return i;
	}
	throw new Error(`The bracket ${open} has no end.`);
}

/** Splits tokens at each comma that is not in a bracket. */
function splitArguments(tokens: Token[]): Token[][] {
	const parts: Token[][] = [[]];
	let depth = 0;
	for (const token of tokens) {
		if (token.kind === 'symbol' && '([{'.includes(token.text)) depth++;
		if (token.kind === 'symbol' && ')]}'.includes(token.text)) depth--;
		if (depth === 0 && token.kind === 'symbol' && token.text === ',') parts.push([]);
		else parts.at(-1)!.push(token);
	}
	return parts.filter((part) => part.length > 0);
}

/** Reads the attribute section `[A, B(...)]` at `from`. Returns its attributes and its end. */
function readAttributes(tokens: Token[], from: number): { attributes: Attribute[]; next: number } {
	const end = closing(tokens, from);
	const attributes = splitArguments(tokens.slice(from + 1, end)).map((part) => {
		let i = 0;
		const name: string[] = [];
		while (i < part.length && (part[i]!.kind === 'name' || part[i]!.text === '.')) {
			name.push(part[i]!.text);
			i++;
		}
		if (part[i]?.text === '<') i = closing(part, i) + 1;
		const args =
			part[i]?.text === '('
				? splitArguments(part.slice(i + 1, closing(part, i))).map((arg): Argument => {
						const named = arg[0]?.kind === 'name' && arg[1]?.text === '=' && arg[2]?.text !== '=';
						return named ? { name: arg[0]!.text, tokens: arg.slice(2) } : { tokens: arg };
					})
				: [];
		return {
			name: name
				.join('')
				.replace(/^.*\./, '')
				.replace(/Attribute$/, ''),
			args,
		};
	});
	return { attributes, next: end + 1 };
}

/** Reads a parameter list from its `(`. */
function readParameters(tokens: Token[], from: number): Parameter[] {
	return splitArguments(tokens.slice(from + 1, closing(tokens, from))).map((part) => {
		const attributes: Attribute[] = [];
		let i = 0;
		while (part[i]?.text === '[') {
			const read = readAttributes(part, i);
			attributes.push(...read.attributes);
			i = read.next;
		}
		const assign = part.findIndex((token, index) => index >= i && token.text === '=');
		const head = assign === -1 ? part.slice(i) : part.slice(i, assign);
		return { name: head.at(-1)?.text ?? '', attributes, optional: assign !== -1 };
	});
}

/**
 * The classes of a file, with their attributes, their methods with attributes, and their
 * constants. A partial class shows once for each file part.
 */
export function readClasses(code: string): Class[] {
	const tokens = tokenize(code);
	const classes: Class[] = [];
	// The classes whose body is open, with the brace depth of the body.
	const open: { type: Class; depth: number }[] = [];
	let depth = 0;
	let attributes: Attribute[] = [];

	for (let i = 0; i < tokens.length; i++) {
		const token = tokens[i]!;
		const previous = tokens[i - 1]?.text;
		const atStart = previous === undefined || ['{', '}', ';', ']'].includes(previous);

		if (token.text === '[' && atStart) {
			const read = readAttributes(tokens, i);
			attributes.push(...read.attributes);
			i = read.next - 1;
		} else if (
			token.kind === 'name' &&
			['class', 'struct', 'record', 'interface'].includes(token.text)
		) {
			const type: Class = {
				name: tokens[i + 1]!.text,
				attributes,
				outer: open.map((entry) => entry.type.name),
				methods: [],
				constants: {},
			};
			classes.push(type);
			attributes = [];
			// The body starts at the first `{` after the declaration, or a `;` ends it.
			let j = i + 1;
			while (j < tokens.length && !['{', ';'].includes(tokens[j]!.text)) {
				j = tokens[j]!.text === '(' ? closing(tokens, j) + 1 : j + 1;
			}
			if (tokens[j]?.text === '{') {
				depth++;
				open.push({ type, depth });
			}
			i = j;
		} else if (token.text === 'const' && open.at(-1)?.depth === depth) {
			const assign = tokens.findIndex((t, index) => index > i && t.text === '=');
			const end = tokens.findIndex((t, index) => index > assign && t.text === ';');
			open.at(-1)!.type.constants[tokens[assign - 1]!.text] = tokens.slice(assign + 1, end);
			attributes = [];
			i = end;
		} else if (
			token.text === '(' &&
			open.at(-1)?.depth === depth &&
			tokens[i - 1]?.kind === 'name'
		) {
			// A method: modifiers, a return type, a name, and the parameters. Only a method with
			// attributes is of interest. A call in an expression body has none.
			if (attributes.length > 0) {
				open.at(-1)!.type.methods.push({ attributes, parameters: readParameters(tokens, i) });
			}
			attributes = [];
			i = closing(tokens, i);
		} else if (token.text === '{') {
			depth++;
			attributes = [];
		} else if (token.text === '}') {
			if (open.at(-1)?.depth === depth) open.pop();
			depth--;
			attributes = [];
		} else if (token.text === ';') {
			attributes = [];
		}
	}
	return classes;
}
