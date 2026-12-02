import { z } from 'astro/zod';

/** One line of a drawing of the overlay. */
const overlayLine = z.union([
	z.string(),
	z.object({
		text: z.string(),
		/** The color of the line: a message, the input hint, or an error. */
		tone: z.enum(['text', 'input', 'error']).default('text'),
		/** A next line of a message: no prompt, indented by two characters. */
		more: z.boolean().default(false),
	}),
]);

/** Frontmatter fields that the theme adds to each page. */
export const pageSchema = z.object({
	/** Shows the label "Default service": the page is about Optio on the Custos site. */
	defaultService: z.boolean().default(false),
	/** Shows a feature badge for each feature that the page needs from a service. */
	needs: z.array(z.enum(['events', 'questions'])).default([]),
	/** Shows the status mark of the fact that the page is the home of. */
	status: z.enum(['experimental', 'unstable', 'untested']).optional(),
	/** Shows the description below the title as the lead. */
	lead: z.boolean().default(true),
	/** A home or tour page: the figure next to the hero text. */
	heroFigure: z
		.object({
			overlay: z.array(overlayLine).default([]),
			/** The text of a screenshot placeholder, or the caption of the overlay drawing. */
			caption: z.string().optional(),
		})
		.optional(),
	/** Short lines below the actions of the hero. Each line can hold inline HTML. */
	heroNotes: z.array(z.string()).default([]),
});

/**
 * Keys of the i18n files of a site, in addition to the keys of Starlight and the theme. The
 * `site.*` keys are the texts of the theme that differ by site; the keys of the header and footer
 * links are free. A translation can leave a key out: the English text is the fallback.
 */
export const siteStringsSchema = z
	.object({
		/** The line of the wordmark, for example "the app on your PC". */
		'site.line': z.string(),
		/** The text of the link to the other site. */
		'site.other': z.string(),
		/** The fixed legal text of the footer. */
		'site.legal': z.string(),
	})
	.partial()
	.catchall(z.string());

export type OverlayLine = z.infer<typeof overlayLine>;
