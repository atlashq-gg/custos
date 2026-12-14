// @ts-check
import starlight from "@astrojs/starlight";
import { defineConfig } from "astro/config";
import siteTheme from "site-theme";

// This site shares its host with the Optio service. The reverse proxy sends /.well-known/, /api/,
// /grant, /health/, and /oauth2callback to Optio, so no page may use these paths.
//
// The sidebar lists each page of the site map. A page with no content yet shows as WIP. Each
// top-level group is one section of the site; the side menu shows the section of the page.
export default defineConfig({
  site: "https://optio.atlashq.gg",
  trailingSlash: "always",
  integrations: [
    starlight({
      title: "Optio",
      defaultLocale: "root",
      locales: { root: { label: "English", lang: "en" } },
      favicon: "/favicon.svg",
      lastUpdated: false,
      pagination: true,
      credits: false,
      sidebar: [
        {
          label: "Optio",
          items: [
            { label: "Features", link: "/features/" },
            { label: "Discord commands", link: "/commands/" },
            { label: "Release notes", link: "/releases/" },
          ],
        },
        {
          label: "Players",
          items: [
            { label: "Players", link: "/players/" },
            { label: "Get access", link: "/players/access/" },
            { label: "Messages you see", link: "/players/messages/" },
            { label: "Ask Optio", link: "/players/ask/" },
            { label: "What Optio remembers", link: "/players/memories/" },
            {
              label: "Reminders and scheduled questions",
              link: "/players/reminders/",
            },
            {
              label: "Name depots and set stock targets",
              link: "/players/targets/",
            },
            {
              label: "Production and MPF orders",
              link: "/players/production/",
            },
            { label: "Leaderboard", link: "/players/leaderboard/" },
            { label: "How much you can ask", link: "/players/limits/" },
            { label: "Who can see what", link: "/players/privacy/" },
            {
              label: "Use the records in your own AI app",
              link: "/players/ai-apps/",
            },
          ],
        },
        {
          label: "Regiments",
          items: [
            { label: "What your regiment gets", link: "/regiments/" },
            {
              label: "Get Optio for your regiment",
              link: "/regiments/get-optio/",
            },
          ],
        },
        {
          label: "Manage your regiment",
          items: [
            { label: "First setup", link: "/manage/" },
            { label: "Who can do what", link: "/manage/rights/" },
            { label: "Access to the records", link: "/manage/records-access/" },
            { label: "Access to Optio", link: "/manage/optio-access/" },
            { label: "Limits and usage", link: "/manage/limits/" },
            { label: "Regiment instructions", link: "/manage/instructions/" },
            { label: "Moderation", link: "/manage/moderation/" },
            { label: "Share with allies", link: "/manage/allies/" },
            { label: "Leaderboard", link: "/manage/leaderboard/" },
            { label: "Members and wars", link: "/manage/members-and-wars/" },
          ],
        },
        {
          label: "Run it yourself",
          items: [
            { label: "Overview", link: "/run/" },
            { label: "Deploy", link: "/run/deploy/" },
            { label: "Reverse proxy", link: "/run/reverse-proxy/" },
            { label: "Configure", link: "/run/configure/" },
            { label: "Onboard regiments and users", link: "/run/onboard/" },
            { label: "Upgrade", link: "/run/upgrade/" },
            { label: "Back up and restore", link: "/run/backup/" },
            { label: "Monitor", link: "/run/monitor/" },
            { label: "Operator controls", link: "/run/operator/" },
            { label: "Extend", link: "/run/extend/" },
            { label: "Tell your players", link: "/run/tell-your-players/" },
          ],
        },
      ],
      plugins: [
        siteTheme({
          nav: [
            { key: "nav.players", link: "/players/" },
            { key: "nav.regiments", link: "/regiments/" },
            { key: "nav.manage", link: "/manage/" },
            { key: "nav.run", link: "/run/" },
          ],
          action: {
            key: "nav.getCustos",
            link: "https://custos.atlashq.gg/about/download/",
          },
          otherSite: "https://custos.atlashq.gg/",
          footer: [
            { key: "footer.features", link: "/features/" },
            { key: "footer.commands", link: "/commands/" },
            { key: "footer.players", link: "/players/" },
            { key: "footer.regiments", link: "/regiments/" },
            { key: "footer.manage", link: "/manage/" },
            { key: "footer.run", link: "/run/" },
            { key: "footer.releases", link: "/releases/" },
            { key: "footer.privacy", link: "/players/privacy/" },
            {
              key: "footer.security",
              link: "https://custos.atlashq.gg/project/security/",
            },
            {
              key: "footer.licences",
              link: "https://custos.atlashq.gg/project/legal/",
            },
            {
              key: "footer.contribute",
              link: "https://custos.atlashq.gg/project/contribute/",
            },
            {
              key: "footer.github",
              link: "https://github.com/atlashq-gg/custos",
            },
            { key: "footer.discord", link: "https://discord.gg/atlashq" },
          ],
        }),
      ],
    }),
  ],
});
