# Changelog

## Unreleased

The first version of the two documentation sites: the shared theme, the site maps, and one sample page for each page type.

- Two Astro and Starlight sites: `custos/` for custos.atlashq.gg and `optio/` for optio.atlashq.gg.
- A shared Starlight plugin in `theme/` with the look of the design system "Custos and Optio sites": the header with the link to the other site, the side menu of the current section with the search field, the table of contents, the footer, the hero, and the components of the pages.
- Each page of the site maps is in the sidebar. A page with no content shows as a WIP entry with no link.
- English at the root paths. With more languages, a script selects the language of the reader.
- The directory of services, with the entry of Optio.
- The pages of the two site maps for players, regiment leaders, regiment admins, operators, service developers, and contributors.
- The pages that come from the repository, made at each build by a content loader in `sources/`: the release notes of each site, the settings file of Custos, the chapters and the changes of the specification, the schemas (also as files below `/schemas/`), the Discord commands from the code of Optio and Server, and the configuration of Optio and Server.
- A tag `site-X.Y.Z` attaches one archive of each site to a GitHub release.
