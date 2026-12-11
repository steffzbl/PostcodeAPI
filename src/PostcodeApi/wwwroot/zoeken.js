// Testpagina PostcodeAPI: test de API die deze pagina serveert, als ingelogde gebruiker (sessiecookie).
(async () => {
  'use strict';
  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const sleutelZoek = s => String(s ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
  const naarInloggen = () => location.replace('/beheer?terug=zoeken');

  // ---- Ingelogd? Anders naar het inlogscherm.
  let ik = null;
  try {
    const res = await fetch('/beheer/api/start', { credentials: 'same-origin' });
    ik = res.ok ? await res.json() : null;
  } catch { /* API niet bereikbaar: hieronder melden */ }
  if (ik && !ik.ingelogd) { naarInloggen(); return; }
  if (ik) {
    $('wie').textContent = ik.naam;
    $('naar-beheer').hidden = false;
    $('uitloggen').hidden = false;
    $('uitloggen').addEventListener('click', async () => {
      await fetch('/beheer/api/uitloggen', { method: 'POST', headers: { 'X-Beheer': '1' }, credentials: 'same-origin' }).catch(() => {});
      naarInloggen();
    });
  }

  async function toonStatus() {
    const hint = $('status');
    try {
      const res = await roep('/status');
      hint.textContent = res.ok
        ? `Geladen: ${res.data.activeTable}, ${res.data.count.toLocaleString('nl-NL')} adressen, bron ${res.data.sourceDate ?? 'onbekend'}.`
        : 'Nog geen BAG geladen (503): draai de lader, zie README.';
      hint.className = 'hint status' + (res.ok ? '' : ' uit');
    } catch { hint.textContent = 'API niet bereikbaar.'; hint.className = 'hint status uit'; }
  }

  function log(tekst) {
    const regel = document.createElement('div');
    regel.textContent = `${new Date().toLocaleTimeString('nl-NL')}  ${tekst}`;
    $('log').prepend(regel);
  }

  async function roep(pad, signal) {
    const start = performance.now();
    const res = await fetch(pad, { signal, credentials: 'same-origin' });
    if (res.status === 401) { naarInloggen(); throw new DOMException('Niet ingelogd', 'AbortError'); }
    const data = await res.json().catch(() => null);
    log(`${res.status}  ${Math.round(performance.now() - start)} ms  GET ${pad}`);
    return { status: res.status, ok: res.ok, data };
  }

  // ---- Markeer de treffer in een naam
  function markeer(naam, zoek) {
    const z = sleutelZoek(zoek);
    if (!z) return esc(naam);
    const plat = [...naam].map(c => sleutelZoek(c) || ' ').join('');
    const i = plat.indexOf(z);
    return i < 0 ? esc(naam) : esc(naam.slice(0, i)) + '<mark>' + esc(naam.slice(i, i + z.length)) + '</mark>' + esc(naam.slice(i + z.length));
  }

  // ---- Herbruikbare autocomplete: invoer + lijst, toetsenbord, vertraging, afbreken van oude aanroepen
  function autocomplete({ invoer, lijst, hint, zoek, toon, kies, minimaal = 1, standaardHint = '' }) {
    let items = [], actief = -1, timer, controller;

    function sluit() { lijst.hidden = true; invoer.setAttribute('aria-expanded', 'false'); actief = -1; }
    function teken() {
      lijst.innerHTML = items.length
        ? items.map((it, i) => `<li role="option" id="${lijst.id}-${i}" aria-selected="${i === actief}" data-i="${i}">${toon(it, invoer.value)}</li>`).join('')
        : '<li class="leeg">Niets gevonden</li>';
      lijst.hidden = false;
      invoer.setAttribute('aria-expanded', 'true');
      if (actief >= 0) { invoer.setAttribute('aria-activedescendant', `${lijst.id}-${actief}`); lijst.children[actief]?.scrollIntoView({ block: 'nearest' }); }
    }
    function kiesItem(i) { if (items[i]) { kies(items[i]); sluit(); } }

    invoer.addEventListener('input', () => {
      clearTimeout(timer);
      controller?.abort();
      const tekst = invoer.value;
      if (sleutelZoek(tekst).length < minimaal) { items = []; sluit(); hint.textContent = standaardHint; return; }
      timer = setTimeout(async () => {
        controller = new AbortController();
        try {
          const res = await zoek(tekst, controller.signal);
          if (!res.ok) { items = []; sluit(); hint.textContent = res.data?.message || `Fout ${res.status}`; return; }
          items = res.data; actief = items.length ? 0 : -1; hint.textContent = standaardHint;
          teken();
        } catch (e) {
          if (e.name !== 'AbortError') { hint.textContent = 'API niet bereikbaar (netwerk?)'; log('Fout: ' + e.message); }
        }
      }, 200);
    });
    invoer.addEventListener('keydown', e => {
      if (lijst.hidden) return;
      if (e.key === 'ArrowDown') { actief = Math.min(items.length - 1, actief + 1); teken(); e.preventDefault(); }
      else if (e.key === 'ArrowUp') { actief = Math.max(0, actief - 1); teken(); e.preventDefault(); }
      else if (e.key === 'Enter') { kiesItem(actief); e.preventDefault(); }
      else if (e.key === 'Escape') { sluit(); }
    });
    lijst.addEventListener('mousedown', e => { const li = e.target.closest('li[data-i]'); if (li) { kiesItem(+li.dataset.i); e.preventDefault(); } });
    invoer.addEventListener('blur', () => setTimeout(sluit, 100));
    return { leeg() { items = []; sluit(); } };
  }

  // ---- Uitkomst tonen
  function toonAdres(res) {
    $('json').textContent = res ? JSON.stringify(res.data, null, 2) : '–';
    if (!res) { $('uitkomst').innerHTML = '<p class="hint">Nog niets gezocht.</p>'; return; }
    if (!res.ok) {
      $('uitkomst').innerHTML = `<div class="melding">${res.status === 404 ? 'Adres niet gevonden.' : esc(res.data?.message || 'Fout ' + res.status)}</div>`;
      return;
    }
    const d = res.data;
    const toev = d.houseNumberAddition ? ' ' + d.houseNumberAddition : '';
    const rijen = [
      ['Straat', d.street], ['Huisnummer', d.houseNumber + toev], ['Postcode', d.postcode],
      ['Plaats', d.city + (d.cityAlternative ? ` (ook: ${d.cityAlternative})` : '')],
      ['Gemeente', d.municipality],
      ['Provincie', d.province + (d.provinceAlternative ? ` (ook: ${d.provinceAlternative})` : '')],
      ['Soort', [d.addressType, (d.purposes || []).join(', '), d.surfaceArea ? d.surfaceArea + ' m²' : ''].filter(Boolean).join(' · ')],
    ];
    const waarschuwing = d.houseNumberAddition === null && (d.houseNumberAdditions || []).length
      ? `<div class="melding ruimte-onder">Kies een toevoeging: ${d.houseNumberAdditions.map(t => esc(t || '(geen)')).join(', ')}</div>` : '';
    $('uitkomst').innerHTML = waarschuwing +
      `<p class="adres">${esc(d.street)} ${esc(d.houseNumber + toev)}<br>${esc(d.postcode.slice(0, 4))} ${esc(d.postcode.slice(4))}  ${esc(d.city)}</p>` +
      `<dl class="resultaat">${rijen.map(([k, v]) => `<dt>${k}</dt><dd>${esc(v || '–')}</dd>`).join('')}</dl>`;
  }

  function vulToevoegingen(select, lijst, gekozen) {
    const opties = (lijst || []);
    select.innerHTML = opties.length > 1 || (opties.length === 1 && opties[0] !== '')
      ? opties.map(t => `<option value="${esc(t)}"${t === gekozen ? ' selected' : ''}>${esc(t || '(geen)')}</option>`).join('')
      : '<option value="">–</option>';
    select.disabled = select.options.length <= 1;
  }

  // ---- Tabs
  for (const [tab, paneel] of [['tab-straat', 'paneel-straat'], ['tab-postcode', 'paneel-postcode']]) {
    $(tab).addEventListener('click', () => {
      for (const t of ['tab-straat', 'tab-postcode']) $(t).setAttribute('aria-selected', String(t === tab));
      $('paneel-straat').hidden = paneel !== 'paneel-straat';
      $('paneel-postcode').hidden = paneel !== 'paneel-postcode';
      toonAdres(null);
    });
  }

  // ---- Eén zoekveld
  const soortTekst = { address: 'adres', street: 'straat', city: 'plaats' };
  const alles = $('alles');
  function zetCursor(pos) { alles.focus(); alles.setSelectionRange(pos, pos); }
  autocomplete({
    invoer: alles, lijst: $('alles-lijst'), hint: $('alles-hint'), minimaal: 2, standaardHint: $('alles-hint').textContent,
    zoek: (q, signal) => roep(`/suggest?q=${encodeURIComponent(q)}&limit=10`, signal),
    toon: (s, q) => `<span>${markeer(s.label, q.replace(/[0-9]+/g, '').trim().split(/\s+/).sort((a, b) => b.length - a.length)[0] || '')}</span>` +
                    `<span class="neven">${esc(soortTekst[s.type] || s.type)}${s.type !== 'city' && s.province ? ' · ' + esc(s.province) : ''}</span>`,
    kies: async s => {
      if (s.type === 'address') {
        alles.value = s.label;
        const pad = `/postcode/${encodeURIComponent(s.postcode)}/${s.houseNumber}${s.houseNumberAddition ? '/' + encodeURIComponent(s.houseNumberAddition) : ''}`;
        const res = await roep(pad);
        toonAdres(res);
        if (res.ok && res.data.houseNumberAddition === null && (res.data.houseNumberAdditions || []).length)
          $('alles-hint').textContent = 'Typ een toevoeging achter het huisnummer, bijv. ' + res.data.houseNumberAdditions.filter(Boolean).slice(0, 3).join(', ');
      } else if (s.type === 'street' && s.postcode) {
        alles.value = s.postcode + ' ';
        zetCursor(alles.value.length);
        $('alles-hint').textContent = `${s.street}, ${s.city}: typ nog het huisnummer.`;
      } else if (s.type === 'street') {
        alles.value = `${s.street}  ${s.city}`;
        zetCursor(s.street.length + 1);
        $('alles-hint').textContent = `Typ het huisnummer achter ${s.street}.`;
      } else {
        alles.value = s.city + ' ';
        zetCursor(alles.value.length);
        $('alles-hint').textContent = `Typ nu de straat in ${s.city}.`;
      }
    },
  });

  // ---- Plaats → straat → huisnummer
  let plaats = null, straat = null;

  autocomplete({
    invoer: $('plaats'), lijst: $('plaats-lijst'), hint: $('plaats-hint'), minimaal: 2,
    zoek: (q, signal) => roep(`/places?q=${encodeURIComponent(q)}&limit=10`, signal),
    toon: (p, q) => `<span>${markeer(p.city, q)}${p.cityAlternative ? ` <span class="neven">(${markeer(p.cityAlternative, q)})</span>` : ''}</span>` +
                    `<span class="neven">${esc(p.municipality || '')}, ${esc(p.province || '')}</span>`,
    kies: p => {
      plaats = p; straat = null;
      $('plaats').value = p.city;
      $('plaats-hint').textContent = `Gemeente ${p.municipality}, ${p.province} · code ${p.cityCode}`;
      $('straat').disabled = false; $('straat').value = ''; $('straat').placeholder = 'Begin met typen, bijv. Binnenhof'; $('straat').focus();
      $('s-nummer').disabled = true; $('s-nummer').value = '';
      vulToevoegingen($('s-toevoeging'), []);
      toonAdres(null);
    },
  });
  $('plaats').addEventListener('input', () => { if (plaats && $('plaats').value !== plaats.city) { plaats = null; $('straat').disabled = true; } });

  autocomplete({
    invoer: $('straat'), lijst: $('straat-lijst'), hint: $('straat-hint'), minimaal: 1,
    zoek: (q, signal) => roep(`/streets?cityCode=${encodeURIComponent(plaats.cityCode)}&q=${encodeURIComponent(q)}&limit=10`, signal),
    toon: (s, q) => `<span>${markeer(s.street, q)}</span>`,
    kies: s => {
      straat = s;
      $('straat').value = s.street;
      $('s-nummer').disabled = false; $('s-nummer').focus();
      toonAdres(null);
    },
  });

  let adresTimer;
  async function zoekOpStraat(toevoeging) {
    const nr = $('s-nummer').value.trim();
    if (!plaats || !straat || !/^[1-9][0-9]{0,4}$/.test(nr)) return;
    const q = new URLSearchParams({ cityCode: plaats.cityCode, street: straat.street, houseNumber: nr });
    if (toevoeging) q.set('houseNumberAddition', toevoeging);
    const res = await roep('/address?' + q);
    toonAdres(res);
    if (res.ok) vulToevoegingen($('s-toevoeging'), res.data.houseNumberAdditions, res.data.houseNumberAddition ?? toevoeging);
    else vulToevoegingen($('s-toevoeging'), []);
  }
  $('s-nummer').addEventListener('input', () => { clearTimeout(adresTimer); adresTimer = setTimeout(() => zoekOpStraat(''), 300); });
  $('s-toevoeging').addEventListener('change', () => zoekOpStraat($('s-toevoeging').value));

  // ---- Postcode + huisnummer
  let pcTimer;
  async function zoekOpPostcode(toevoeging) {
    const pc = $('p-postcode').value.replace(/\s+/g, '').toUpperCase();
    const nr = $('p-nummer').value.trim();
    if (!/^[1-9][0-9]{3}[A-Z]{2}$/.test(pc) || !/^[1-9][0-9]{0,4}$/.test(nr)) return;
    const res = await roep(`/postcode/${pc}/${nr}${toevoeging ? '/' + encodeURIComponent(toevoeging) : ''}`);
    toonAdres(res);
    if (res.ok) vulToevoegingen($('p-toevoeging'), res.data.houseNumberAdditions, res.data.houseNumberAddition ?? toevoeging);
    else vulToevoegingen($('p-toevoeging'), []);
  }
  for (const id of ['p-postcode', 'p-nummer'])
    $(id).addEventListener('input', () => { clearTimeout(pcTimer); pcTimer = setTimeout(() => zoekOpPostcode(''), 300); });
  $('p-toevoeging').addEventListener('change', () => zoekOpPostcode($('p-toevoeging').value));

  toonStatus();
})();
