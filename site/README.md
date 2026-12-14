# Sites

The public documentation sites of the project. They are two static sites, made with [Astro](https://astro.build/) and [Starlight](https://starlight.astro.build/):

| Folder | Site | Content |
|---|---|---|
| `custos/` | `custos.atlashq.gg` | The app, the specification, the directory of services, the project pages. What is true for each service. |
| `optio/` | `optio.atlashq.gg` | Optio and the stockpile records. What is true only for Optio. |
| `theme/` | | The look that the two sites share: a Starlight plugin with the layout, the components, and the styles. |
| `sources/` | | The content loader of the pages that come from the files of the repository. |

## Build and run

Use the Node.js version in `.nvmrc`.

```sh
npm ci
npm test               # tests of the theme and of the loader
npm run check          # type check of the two sites
npm run build          # builds custos/dist/ and optio/dist/
npm run dev:custos     # development server of a site
npm run dev:optio
```

The search works only in a build (`npm run build`, then `npx astro preview` in the folder of the site).

## Pages

Each page is one MDX or Markdown file in `src/content/docs/` of its site, or a page from the repository ([below](#pages-from-the-repository)). The path of the file is the path of the page: `guides/ask.mdx` is `/guides/ask/`.

The sidebar in `astro.config.mjs` lists each page of the site map. Each top-level group is one section of the site, and the side menu shows the section of the current page.

- A sidebar entry with no file is a WIP entry. The side menu shows it with no link and the mark `WIP`. The previous and next links skip it. A header link to a WIP page goes to the first page of its section that has content. A footer link to a WIP page does not show.
- To add a page, write its file. To add a page to the site map, add its sidebar entry.

### Pages from the repository

The changelogs, the specification, the schemas, the settings file of Custos, the Discord commands, and the configuration of Optio and Custos Server come from the files of the repository. These pages have no file in `src/content/docs/`. `src/sources.ts` of each site gives the title, the lead, and the parts of each page. The loader in `sources/` reads the files at each build, so a change of a file changes its page at the next build. In the development server, the page changes at once.

| Part | Source |
|---|---|
| `file` | A full Markdown file without its H1. |
| `section` | The text below a heading, up to the next heading of the same level. With `intro`, up to the next heading of any level. |
| `marked` | The text between `<!-- site:name -->` and `<!-- /site:name -->`. Use these markers only where a heading gives no stable boundary. |
| `settings` | The table of the keys of the TOML example in a section: each key, its default, and its effect. |
| `commands` | The tables of the Discord commands, by role, from the NetCord attributes and the preconditions in the C# files of a folder. |
| `schemas` | Each JSON Schema of a folder. `src/pages/schemas/[file].ts` of the Custos site serves each file at `/schemas/<file>`. |

- `depth` moves the headings of a part, so that its highest heading has that level.
- A link to a file that a page of the site renders goes to that page. `routes` in `src/sources.ts` lists these files. A link to another file of the repository goes to GitHub.
- A heading, a marker, or an i18n key that does not exist stops the build.
- The texts of the site in a page, for example a heading or a column head, are the keys `sources.*` of the i18n file.
- When a page reads a new file outside `site/`, add its path to `.github/workflows/site.yml`.

### Frontmatter

| Field | Use |
|---|---|
| `title` | The H1. |
| `description` | The lead below the H1, in the `mute` color, and the description for search engines. `lead: false` shows no lead. |
| `needs: [events]`, `needs: [questions]` | The feature badge: the page needs a service that shows events, or that answers questions. |
| `status: experimental`, `unstable`, or `untested` | The status mark, on the home page of the fact. |
| `template: splash` | One column with no side menu: home, tour, and error pages. |
| `hero` | Starlight hero: `title`, `tagline` (the lead), `actions`. An action with `variant: primary` is the one primary action of the page. `variant: minimal` is a link with an arrow. |
| `heroNotes` | Short lines below the actions. A line can hold a link in HTML. |
| `heroFigure` | The figure next to the hero text: `overlay` (lines of the overlay) and `caption`. With no `overlay`, the `caption` is the text of a screenshot placeholder. |

### Components

Import the components from `site-theme/components`:

```mdx
import { LinkRow, LinkRows, Overlay } from 'site-theme/components';
```

| Component | Use |
|---|---|
| `<ArrowLink href>` | A link with an arrow. The arrow points up and to the right for a link to another site. |
| `<Links>` | A row of `ArrowLink`, for example the related pages of a section. |
| `<Badge kind value>` | A badge in the text: `kind="needs" value="questions"`, `kind="status" value="experimental"`, `kind="wip"`. |
| `<ServiceBox href link>` | The service box of a Custos guide on a paired topic. The content is the first line; `href` and `link` are the paired page on the Optio site. |
| `<ClientBox href link>` | The client box of an Optio page for players. The content is two sentences on the app; `href` and `link` are the paired guide on the Custos site. |
| `<Overlay lines label>` | A drawing of the overlay. A line is a text, or `{ text, tone: 'input' \| 'error', more: true }`. The first line of a message gets the prompt `>`; a line with `more` is the next line of a message. |
| `<Placeholder text>` | A screenshot or diagram that does not exist yet. The text says what it must show: `[SCREENSHOT PLACEHOLDER: ...]`. |
| `<LinkRow href title action>` | A strip: a title, one sentence (the content), and an arrow circle. `<LinkRows>` holds a list of strips; `<LinkRows columns>` puts them in columns. |
| `<Section title id>` | A section of a splash page, with its H2. |
| `<Results numbered>` with `<Result title href link>` | The results of a home or tour page. |
| `<Panel as>` and `<Grid min>` | Large surfaces in a grid, for example one panel for each OS. |

Starlight also gives `Aside` (`:::note`, `:::tip`, `:::caution`, `:::danger`), `Steps`, `Tabs`, and `LinkButton`. Use `<details>` for a details zone, and `<details class="faq">` for a question of the FAQ. Wrap a comparison table in `<div class="compare">`. Use `<kbd>` for a key.

The Custos site also has `<Directory />` (`custos/src/components/Directory.astro`): the cards of the directory, from the files in `custos/src/content/directory/`.

## Writing rules

- Write in a plain, direct voice: short sentences, the active voice, one instruction in each sentence. Address the reader as "you". The project is "we". Say why when it helps the reader to trust or to understand a fact.
- Names: "Custos" or "the Custos app". "Optio" by name, not "the default service". A service in general is "the backend" or "the backend service". On a page for players, admins, or leaders, write "the stockpile records", not "Custos Server", and "your regiment's Discord server", not "guild". The name Custos Server shows only on operator and developer pages. In text for people, a production request is an "MPF order".
- Windows comes before Linux. Write "both factions".
- A page holds no version number, date, or count.
- A page holds no placeholder: no text in brackets for a fact that is not known, and no placeholder for a screenshot. Write the fact, or leave the sentence out. Do not invent a fact. Example addresses use `example.com`.
- A link label is short and names its target: "Fix a problem", "Privacy Statement". It has no suffix such as ", on the Optio site". When the target is on the other site and the label alone is not clear, put the name of the product in the label: "Ask a question in Custos". A link to the other site goes to the paired page, not to the home page of the other site.
- Each fact has one home page. Another page gives one line and a link to it.
- The specification, the schemas, the changelogs, the settings reference, and the command reference come from the repository. Do not copy them into a page by hand.

## Languages

English is the default language, at the root paths. Each other language gets a prefix: `/fr/players/`.

To add a language to a site:

1. Add the locale to `locales` in `astro.config.mjs`, for example `fr: { label: 'Français', lang: 'fr' }`.
2. Copy `src/content/i18n/en.json` to `src/content/i18n/fr.json`, and translate the values. Add `fr.json` to `theme/i18n/` and to `injectTranslations` in `theme/index.ts`.
3. Add the translated pages in `src/content/docs/fr/`, with the same file paths as the English pages. A page with no translation shows the English text and a notice.
4. Add the translated sidebar labels with the `translations` field of each sidebar entry.

With two or more languages, an inline script in each page selects the language. It uses the language that the reader selected in the language menu, else the first browser language that the site supports, else English. It sends the reader to the same page in that language. The script is in `theme/language.js`.

## Serving

A tag `site-X.Y.Z` makes a GitHub release with one archive for each site: `custos-site-X.Y.Z.tar.gz` and `optio-site-X.Y.Z.tar.gz`. Each archive holds the built files of its site. Serve the files with a static file server.

The Optio site shares its host with the Optio service. The reverse proxy sends these paths to Optio, and all other paths to the files of the site:

| Path | Owner |
|---|---|
| `/.well-known/*` | Optio |
| `/api/*` | Optio |
| `/grant*` | Optio |
| `/oauth2callback` | Optio |
| `/health/*` | Optio |
| All other paths | The site |

An example for Caddy. It serves the two sites, and the public routes of the services that [deploy/README.md](../deploy/README.md) gives. The files of the sites are in `/srv/custos-site` and `/srv/optio-site`. Optio is at `optio:8080`, and Custos Server is at `server:8080`.

```caddy
(site_404) {
	handle_errors 404 {
		root * {args[0]}
		rewrite * /404.html
		file_server
	}
}

custos.example.com {
	root * /srv/custos-site
	file_server
	import site_404 /srv/custos-site
}

optio.example.com {
	@optio path /.well-known/* /api/* /grant /grant/* /health/* /oauth2callback
	handle @optio {
		reverse_proxy optio:8080 {
			flush_interval -1
		}
	}
	handle {
		root * /srv/optio-site
		file_server
	}
	import site_404 /srv/optio-site
}

records.example.com {
	@server path /mcp /.well-known/oauth-protected-resource /.well-known/oauth-protected-resource/*
	handle @server {
		reverse_proxy server:8080
	}
	handle {
		respond 404
	}
}
```

- `flush_interval -1` sends each event of the stream `/api/v1/stream` at once. Caddy does not limit the time of a response, so the stream runs until Optio closes it.
- Caddy keeps the `Host` header, and sends `X-Forwarded-For` and `X-Forwarded-Proto`.
- The host of the records gives no route to the other paths of Custos Server.

The site loads no script and no font from a third party.

## License

MIT ([LICENSE](LICENSE)). The fonts Figtree, Gabarito, and JetBrains Mono are under the SIL Open Font License 1.1. The build copies them from their packages.
