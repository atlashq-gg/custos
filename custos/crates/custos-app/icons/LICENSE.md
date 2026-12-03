# Icon license

The PNG and ICO files in this folder are not under the MIT license of Custos.

- Source: `Images/MapIcons/MapIconSalvage.TGA` in the Foxhole War API repository, https://github.com/clapfoot/warapi, commit `0d393cbd2d53`.
- Author: Siege Camp, the developer of Foxhole.
- License: Creative Commons Attribution-NonCommercial 4.0 International (CC BY-NC 4.0), https://creativecommons.org/licenses/by-nc/4.0/. The full text is in [LICENSE.md](https://github.com/clapfoot/warapi/blob/master/LICENSE.md) of the source repository.
- Changes: converted from TGA to PNG. Scaled from 48 × 48 pixels to 32, 128, 256, and 512 pixels with bicubic (Catmull-Rom) filtering and a transparent margin of 4 %. Sharpened with an unsharp mask. `icon.ico` holds the 32, 128, and 256 pixel PNG files without a change. `cargo tauri icon` scaled `icon.png` down to the logos of the MSIX package: `Square44x44Logo.png`, `Square150x150Logo.png`, and `StoreLogo.png` (50 pixels).

Custos is not made or endorsed by Siege Camp.

The NonCommercial term also applies to each package that holds these files, for example the AppImage and the MSIX package. Nobody can sell such a package or use it for a commercial purpose. To remove that limit, replace these files with icons under a permissive license.
