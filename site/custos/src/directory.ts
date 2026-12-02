import { z } from 'astro/zod';

/** A value that is not known yet, in brackets: "[OPERATOR]". Only the entry of Optio has these. */
const placeholder = z.string().regex(/^\[[^\]]+\]$/);

/**
 * One entry of the directory of services: one file for each service. The file name is the slug
 * of the service. The Maintainer reviews each entry.
 */
export const directoryEntry = z.object({
	/** The name that the app shows. Equal to `service_name` in the discovery document. */
	name: z.string(),
	/** The value for the settings file. HTTPS. */
	service_url: z.url().startsWith('https://'),
	/** The documentation for players. Equal to `service_documentation`, if present. */
	documentation_url: z.url(),
	/** Plain text, 160 characters at most. */
	summary: z.string().max(160),
	/** The group or person that runs the service. */
	operator: z.string(),
	/** A public channel, for example a Discord invite. */
	contact: z.union([z.url(), placeholder]),
	access: z.enum(['open', 'invite', 'one-regiment']),
	/** One line: how to ask for an account. */
	access_note: z.string().max(160),
	features: z.array(z.enum(['upload', 'stream', 'query'])).min(1),
	/** What the service stores and who reads it. */
	privacy_url: z.url(),
	/** The last Custos version that the operator tested. */
	custos_tested: z.union([z.string().regex(/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/), placeholder]),
	/** `optio` tells the player that the pages of the Optio site apply. */
	based_on: z.enum(['optio', 'own']),
	/** The date of the pull request. */
	added: z.coerce.date(),
	source_url: z.url().optional(),
	license: z.string().optional(),
	languages: z.array(z.string()).optional(),
	shards: z.array(z.string()).optional(),
	/** Marks the default service of the app. Only the entry of Optio sets it. */
	default: z.boolean().default(false),
});
