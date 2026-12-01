// The overlay page on Windows. Custos keeps the lines (lines.rs in custos-core) and calls render() at
// each change. Each line has the times when it shows and when newer lines push it out, in milliseconds
// from the render. The page shows each line in its time, and types it at the rate of Custos.
"use strict";

const CURSOR = "█";
const lines = document.getElementById("lines");
const prompt = document.getElementById("prompt");
// For each line: its characters, its times, the state at the last frame, and its elements.
let shown = [];
let rendered = 0;
let rate = 60;
let frame = 0;
// The line that the user types at the prompt, or null while the game has the keyboard. Custos keeps
// the line (overlay.rs) and calls renderInput() after each key.
let input = null;
// The colors of the configuration (style() in layout.rs of custos-core), after overlay.css.
const colors = document.createElement("style");
document.head.append(colors);

// Shows the lines. Custos calls it (overlay.rs).
function render(page) {
    document.body.classList.toggle("bottom", !page.top);
    document.body.classList.toggle("right", !page.left);
    document.body.classList.toggle("align-right", page.alignRight);
    document.body.style.setProperty("--cursor-period", `${page.period}s`);
    if (colors.textContent !== page.style) {
        colors.textContent = page.style;
    }
    rate = page.rate;
    shown = page.rows.map((row) => {
        const label = document.createElement("label");
        if (row.error) {
            label.className = "custos-error";
        }
        label.hidden = true;
        const typed = document.createTextNode("");
        const cursor = document.createElement("span");
        cursor.textContent = CURSOR;
        const rest = document.createElement("span");
        rest.className = "rest";
        label.append(row.prompt, typed, cursor, rest);
        return { text: Array.from(row.text), show: row.show, hide: row.hide, count: -1, label, typedNode: typed, cursor, rest };
    });
    lines.replaceChildren(...shown.map((line) => line.label));
    cancelAnimationFrame(frame);
    rendered = performance.now();
    type(rendered);
}

// Shows each line in its time, and its typed part. While no line types, shows the prompt. Draws
// frames only while a line types or a time is still to come.
function type(now) {
    const elapsed = now - rendered;
    let typing = false;
    let waiting = false;
    for (const line of shown) {
        line.label.hidden = elapsed < line.show || (line.hide !== null && elapsed >= line.hide);
        waiting ||= line.hide !== null && elapsed < line.hide;
        const count = Math.max(0, Math.min(line.text.length, Math.floor(((elapsed - line.show) * rate) / 1000)));
        typing ||= count < line.text.length;
        if (count !== line.count) {
            line.count = count;
            line.typedNode.data = line.text.slice(0, count).join("");
            line.rest.textContent = line.text.slice(count).join("");
            line.cursor.hidden = count === line.text.length;
        }
    }
    prompt.hidden = typing && input === null;
    frame = typing || waiting ? requestAnimationFrame(type) : 0;
}

// Shows the lines of the query in their area. They do not type. Custos calls it (overlay.rs).
function renderQuery(rows) {
    document.getElementById("query").replaceChildren(
        ...rows.map((row) => {
            const label = document.createElement("label");
            label.className = row.class;
            label.textContent = row.prompt + row.text;
            return label;
        }),
    );
}

const typedNode = document.createElement("span");
prompt.insertBefore(typedNode, prompt.querySelector(".cursor"));

function renderInput(text) {
    input = text;
    typedNode.textContent = text ?? "";
    document.body.classList.toggle("typing", text !== null);
    if (text !== null) {
        prompt.hidden = false;
    }
}

// While the overlay has the keyboard, each key goes to Custos.
document.addEventListener("keydown", (event) => {
    if (input === null) {
        return;
    }
    event.preventDefault();
    window.__TAURI__.core.invoke("overlay_key", { key: event.key });
});

// Gives Custos the number of characters in a line of the page, so that it wraps the lines and counts
// them for the limit (lines.rs in custos-core).
function reportWidth() {
    const context = document.createElement("canvas").getContext("2d");
    context.font = getComputedStyle(prompt).font;
    const sample = "M".repeat(100);
    const charWidth = context.measureText(sample).width / sample.length;
    if (charWidth > 0) {
        // The window has the width of the overlay. The body is only as wide as its longest line.
        const chars = Math.max(1, Math.floor(document.documentElement.clientWidth / charWidth));
        window.__TAURI__.core.invoke("overlay_width", { chars });
    }
}
window.addEventListener("resize", reportWidth);
reportWidth();
