// Vertalingen voor de pagina's. Nederlands is de brontaal: de teksten in de HTML en in t('…') zijn de sleutels van
// talen/xx.json ("Nederlandse tekst": "vertaling"). {0}, {1} … zijn invulplekken. Een ontbrekende vertaling blijft
// Nederlands. De taal komt van de server (/taal: instelling in het beheer, anders Taal uit de compose).
window.I18n = (() => {
  'use strict';
  let taal = 'nl', woorden = {}, patronen = [];
  const plek = /\{(\d+)\}/g;
  const escRegex = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

  function t(tekst, ...args) {
    const s = String(tekst ?? '');
    let uit = woorden[s];
    if (uit === undefined) {
      // Teksten met getallen of namen erin (bijv. meldingen van de server): via de patronen
      for (const p of patronen) {
        const m = p.regex.exec(s);
        if (m) { uit = p.naar.replace(plek, (_, i) => m[+i + 1] ?? ''); break; }
      }
      if (uit === undefined) uit = s;
    }
    return args.length ? uit.replace(plek, (_, i) => args[+i] ?? '') : uit;
  }

  const overslaan = new Set(['SCRIPT', 'STYLE', 'CODE', 'PRE', 'TEXTAREA']);
  function vertaalDom(wortel) {
    if (taal === 'nl') return;
    const loper = document.createTreeWalker(wortel, NodeFilter.SHOW_TEXT, {
      acceptNode: n => n.parentElement && !overslaan.has(n.parentElement.tagName) && n.nodeValue.trim() ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT,
    });
    const knopen = [];
    while (loper.nextNode()) knopen.push(loper.currentNode);
    for (const n of knopen) {
      const kern = n.nodeValue.trim();
      const nieuw = t(kern.replace(/\s+/g, ' '));
      if (nieuw !== kern.replace(/\s+/g, ' ')) n.nodeValue = n.nodeValue.replace(kern, nieuw);
    }
    for (const el of wortel.querySelectorAll('[placeholder],[title],[aria-label],[data-titel]'))
      for (const a of ['placeholder', 'title', 'aria-label', 'data-titel'])
        if (el.hasAttribute(a)) el.setAttribute(a, t(el.getAttribute(a).trim().replace(/\s+/g, ' ')));
  }

  const klaar = (async () => {
    try {
      const res = await fetch('/taal', { credentials: 'same-origin' });
      if (res.ok) {
        const d = await res.json();
        taal = d.taal || 'nl';
        if (taal !== 'nl') {
          const w = await fetch(`/talen/${encodeURIComponent(taal)}.json`, { credentials: 'same-origin' });
          woorden = w.ok ? await w.json() : {};
          patronen = Object.entries(woorden)
            .filter(([k]) => /\{\d+\}/.test(k))
            .map(([k, v]) => ({ regex: new RegExp('^' + escRegex(k).replace(/\\\{\d+\\\}/g, '(.+?)') + '$'), naar: v }));
        }
      }
    } catch { /* dan Nederlands */ }
    document.documentElement.lang = taal;
    document.title = t(document.title);
    vertaalDom(document.body);
    return taal;
  })();

  return {
    klaar,
    t,
    vertaalDom,
    get taal() { return taal; },
    get locale() { return taal === 'nl' ? 'nl-NL' : taal === 'en' ? 'en-GB' : taal; },
  };
})();
