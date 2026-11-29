"use strict";

const PAGE_SIZE = 12;
const DATA_URL = "status.json";

const STATUS_LABELS = {
    ready: "Готов",
    partial: "Частично",
    outdated: "Устарел",
    planned: "На примете",
};

const MAX_AVATARS = 3;

const els = {
    search: document.getElementById("search"),
    tabs: document.getElementById("tabs"),
    mods: document.getElementById("mods"),
    pager: document.getElementById("pager"),
    tplMod: document.getElementById("tpl-mod"),
    tplPlanned: document.getElementById("tpl-planned"),
};

let data = { mods: [], authors: {} };

function readState() {
    const p = new URLSearchParams(location.search);
    const status = p.get("status") || "";
    return {
        status: STATUS_LABELS[status] ? status : "",
        q: p.get("q") || "",
        page: Math.max(1, parseInt(p.get("page"), 10) || 1),
    };
}

function writeState(state, push) {
    const p = new URLSearchParams();
    if (state.status) p.set("status", state.status);
    if (state.q) p.set("q", state.q);
    if (state.page > 1) p.set("page", state.page);
    const url = location.pathname + (p.toString() ? "?" + p : "");
    if (push) history.pushState(null, "", url);
    else history.replaceState(null, "", url);
}

function normalize(s) {
    return (s || "").toLowerCase().replace(/ё/g, "е").trim();
}

function filterMods(state) {
    const q = normalize(state.q);
    return data.mods.filter(m =>
        (!state.status || m.status === state.status) &&
        (!q || [m.name, m.id, m.guid].some(v => normalize(v).includes(q))));
}

function sortMods(mods) {
    return mods.slice().sort((a, b) => {
        const ap = a.status === "planned", bp = b.status === "planned";
        if (ap !== bp) return ap ? 1 : -1;
        if (!ap && a.updated !== b.updated) return (b.updated || "").localeCompare(a.updated || "");
        return (a.name || "").localeCompare(b.name || "", "ru");
    });
}

function formatDate(iso) {
    const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso || "");
    return m ? `${m[3]}.${m[2]}.${m[1]}` : "";
}

function field(root, name) {
    return root.querySelector(`[data-field="${name}"]`);
}

function renderCard(mod) {
    const planned = mod.status === "planned";
    const node = (planned ? els.tplPlanned : els.tplMod).content.firstElementChild.cloneNode(true);

    const name = field(node, "name");
    name.textContent = mod.name || mod.id;
    name.title = mod.name || mod.id;
    name.href = mod.nexus;

    const badge = field(node, "status");
    badge.textContent = STATUS_LABELS[mod.status] || mod.status || "?";
    badge.classList.add(mod.status);

    if (planned) return node;

    const version = [mod.modVersion && "v" + mod.modVersion, mod.updated && "обн. " + formatDate(mod.updated)]
        .filter(Boolean).join(" • ");
    field(node, "version").textContent = version;
    field(node, "rmt").textContent = mod.requiresRmt ? "мин. версия RMT v" + mod.requiresRmt : "";

    const download = field(node, "download");
    if (mod.download) download.href = mod.download;
    else download.hidden = true;

    const comment = field(node, "comment");
    if (mod.comment) comment.querySelector(".popover").textContent = mod.comment;
    else comment.hidden = true;

    renderAuthors(field(node, "authors"), mod.authors || []);
    return node;
}

function renderAuthors(box, keys) {
    const authors = keys.map(k => ({ key: k, ...(data.authors[k] || {}) }));
    for (const a of authors.slice(0, MAX_AVATARS)) box.append(renderAvatar(a));

    const rest = authors.length - MAX_AVATARS;
    if (rest > 0) {
        const more = document.createElement("span");
        more.className = "avatar";
        more.textContent = "+" + rest;
        more.title = authors.slice(MAX_AVATARS).map(displayName).join(", ");
        box.append(more);
    }
}

function displayName(a) {
    return a.name || a.key;
}

function renderAvatar(a) {
    const url = a.url || (a.github ? "https://github.com/" + a.github : "");
    const el = document.createElement(url ? "a" : "span");
    el.className = "avatar";
    el.title = displayName(a);
    if (url) {
        el.href = url;
        el.target = "_blank";
        el.rel = "noopener";
    }

    const initials = () => { el.textContent = displayName(a).slice(0, 2).toUpperCase(); };
    const src = a.avatar || (a.github ? `https://github.com/${encodeURIComponent(a.github)}.png?size=64` : "");
    if (src) {
        const img = document.createElement("img");
        img.src = src;
        img.alt = "";
        img.loading = "lazy";
        img.onerror = () => { img.remove(); initials(); };
        el.append(img);
    } else {
        initials();
    }
    return el;
}

function renderPager(page, pages) {
    els.pager.replaceChildren();
    if (pages <= 1) return;

    const button = (label, target, opts = {}) => {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = label;
        b.dataset.page = target;
        if (opts.current) b.setAttribute("aria-current", "page");
        if (opts.disabled) b.disabled = true;
        if (opts.aria) b.setAttribute("aria-label", opts.aria);
        return b;
    };

    els.pager.append(button("‹", page - 1, { disabled: page === 1, aria: "Предыдущая страница" }));
    for (const n of pageNumbers(page, pages)) {
        if (n === null) {
            const gap = document.createElement("span");
            gap.textContent = "…";
            els.pager.append(gap);
        } else {
            els.pager.append(button(String(n), n, { current: n === page }));
        }
    }
    els.pager.append(button("›", page + 1, { disabled: page === pages, aria: "Следующая страница" }));
}

function pageNumbers(page, pages) {
    const keep = new Set([1, pages, page - 1, page, page + 1]);
    const result = [];
    for (let n = 1; n <= pages; n++) {
        if (keep.has(n)) result.push(n);
        else if (result[result.length - 1] !== null) result.push(null);
    }
    return result;
}

function render() {
    const state = readState();
    const list = sortMods(filterMods(state));
    const pages = Math.max(1, Math.ceil(list.length / PAGE_SIZE));
    const page = Math.min(state.page, pages);

    for (const b of els.tabs.querySelectorAll("button")) {
        const active = b.dataset.status === state.status;
        b.classList.toggle("active", active);
        b.setAttribute("aria-pressed", active);
    }
    if (els.search.value !== state.q) els.search.value = state.q;

    if (list.length === 0) {
        showState(state.q ? "По запросу ничего не найдено." : "В этом разделе пока пусто.");
    } else {
        els.mods.replaceChildren(...list.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE).map(renderCard));
    }
    renderPager(page, pages);
}

function showState(text) {
    const p = document.createElement("p");
    p.className = "state";
    p.textContent = text;
    els.mods.replaceChildren(p);
}

// ---------- События ----------

els.tabs.addEventListener("click", e => {
    const b = e.target.closest("button[data-status]");
    if (!b) return;
    writeState({ ...readState(), status: b.dataset.status, page: 1 }, true);
    render();
});

els.search.addEventListener("input", () => {
    writeState({ ...readState(), q: els.search.value, page: 1 }, false);
    render();
});

els.pager.addEventListener("click", e => {
    const b = e.target.closest("button[data-page]");
    if (!b || b.disabled) return;
    writeState({ ...readState(), page: Number(b.dataset.page) }, true);
    render();
    els.tabs.scrollIntoView({ behavior: "smooth", block: "start" });
});

window.addEventListener("popstate", render);

document.addEventListener("click", e => {
    const btn = e.target.closest(".comment-btn");
    for (const open of document.querySelectorAll(".comment-btn[aria-expanded='true']")) {
        if (open !== btn) togglePopover(open, false);
    }
    if (btn) togglePopover(btn, btn.getAttribute("aria-expanded") !== "true");
});

document.addEventListener("keydown", e => {
    if (e.key !== "Escape") return;
    for (const open of document.querySelectorAll(".comment-btn[aria-expanded='true']")) togglePopover(open, false);
});

function togglePopover(btn, show) {
    btn.setAttribute("aria-expanded", show);
    btn.nextElementSibling.hidden = !show;
}

// ---------- Загрузка ----------

async function load() {
    try {
        const res = await fetch(DATA_URL, { cache: "no-cache" });
        if (!res.ok) throw new Error("HTTP " + res.status);
        const json = await res.json();
        data = { mods: Array.isArray(json.mods) ? json.mods : [], authors: json.authors || {} };
        render();
    } catch (err) {
        console.error("Не удалось загрузить " + DATA_URL, err);
        showState(location.protocol === "file:"
            ? "Открой сайт через локальный сервер: из file:// браузер не даёт загрузить status.json."
            : "Не удалось загрузить список переводов. Попробуйте обновить страницу.");
    }
}

load();
