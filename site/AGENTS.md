# Agents: site

- This folder holds the two public documentation sites and their shared theme. Read [README.md](README.md) first: it holds the rules for pages, frontmatter, components, writing, and languages.
- The information architecture is decided in a document of the Maintainer. Put each fact on its one home page. Do not move a page to another site or section without the Maintainer.
- The Custos site holds what is true for each service. The Optio site holds what is true only for Optio and the stockpile records.
- Do not copy the specification, the schemas, the changelogs, the settings reference, or the command reference into a page by hand. These pages come from the repository through the loader in `sources/` ([README.md](README.md#pages-from-the-repository)).
- Keep a page evergreen: no version number, date, or count. Do not invent a fact, and leave no placeholder in a page: leave out a fact that is not known.
- Keep all user text of the theme and the sites in the i18n files, not in code.
- The sites load no script and no font from a third party. The Optio site shares its origin with the grant pages of Optio.
- No page of the Optio site may use the paths `/.well-known/`, `/api/`, `/grant`, `/health/`, or `/oauth2callback`.
- Before a commit, run `npm test`, `npm run check`, and `npm run build` in this folder.
- The content of this folder is under MIT.
