// Testpagina PostcodeAPI: test de API die deze pagina serveert, als ingelogde gebruiker (sessiecookie).
// Nederland heeft ook zoeken stap voor stap (plaats → straat → huisnummer); andere landen één zoekveld en postcode.
(async () => {
  'use strict';
  await I18n.klaar;
  const t = I18n.t;
  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const sleutelZoek = s => String(s ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
  const naarInloggen = () => location.replace('/beheer?terug=zoeken');
  const getal = n => Number(n ?? 0).toLocaleString(I18n.locale);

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

  // ---- Land
  let land = 'nl', landen = [];
  const isNl = () => land === 'nl';
  const voorvoegsel = () => isNl() ? '' : '/' + land;
  const standaardPlaceholder = $('alles').placeholder;
  async function laadLanden() {
    const res = await roep('/countries').catch(() => null);
    if (!res?.ok) return;
    landen = res.data.filter(l => l.loaded || l.code === 'nl');
    $('land').innerHTML = landen.map(l => `<option value="${esc(l.code)}">${esc(l.name)}</option>`).join('');
    const bewaard = sessionStorage.getItem('postcodeapi-land');
    if (landen.some(l => l.code === bewaard)) $('land').value = bewaard;
    kiesLand($('land').value);
  }
  function kiesLand(code) {
    land = code || 'nl';
    sessionStorage.setItem('postcodeapi-land', land);
    const info = landen.find(l => l.code === land);
    $('alles').value = '';
    $('alles').placeholder = isNl() ? standaardPlaceholder : t('Bijv. {0}', info?.example || '');
    $('tab-straat').hidden = !isNl();
    if (!isNl()) $('tab-postcode').click();
    $('p-postcode').placeholder = isNl() ? '2513AA' : (info?.example || '').split(' ')[0];
    $('p-postcode').value = $('p-nummer').value = '';
    vulToevoegingen($('p-toevoeging'), []);
    toonAdres(null);
    toonStatus();
  }
  $('land').addEventListener('change', () => kiesLand($('land').value));

  async function toonStatus() {
    const hint = $('status');
    try {
      const res = await roep(voorvoegsel() + '/status');
      hint.textContent = res.ok
        ? t('Geladen: {0}, {1} adressen, bron {2}.', res.data.activeTable, getal(res.data.count), res.data.sourceDate ?? t('onbekend'))
        : t('Nog niets geladen voor dit land: laad het op de beheerpagina.');
      hint.className = 'hint status' + (res.ok ? '' : ' uit');
    } catch { hint.textContent = t('API niet bereikbaar.'); hint.className = 'hint status uit'; }
  }

  function log(tekst) {
    const regel = document.createElement('div');
    regel.textContent = `${new Date().toLocaleTimeString(I18n.locale)}  ${tekst}`;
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
        : `<li class="leeg">${esc(t('Niets gevonden'))}</li>`;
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
          if (!res.ok) { items = []; sluit(); hint.textContent = t(res.data?.message || `Fout ${res.status}`); return; }
          items = res.data; actief = items.length ? 0 : -1; hint.textContent = standaardHint;
          teken();
        } catch (e) {
          if (e.name !== 'AbortError') { hint.textContent = t('API niet bereikbaar (netwerk?)'); log('Fout: ' + e.message); }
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
    if (!res) { $('uitkomst').innerHTML = `<p class="hint">${esc(t('Nog niets gezocht.'))}</p>`; return; }
    if (!res.ok) {
      $('uitkomst').innerHTML = `<div class="melding">${esc(res.status === 404 && res.data?.message === 'Address not found'
        ? t('Adres niet gevonden.') : t(res.data?.message || 'Fout ' + res.status))}</div>`;
      return;
    }
    const d = res.data;
    const nummer = d.houseNumberText || (d.houseNumber + (d.houseNumberAddition ? ' ' + d.houseNumberAddition : ''));
    const pc = isNl() ? `${d.postcode.slice(0, 4)} ${d.postcode.slice(4)}` : d.postcode;
    const rijen = [
      [t('Straat'), d.street + (d.streetAlternative ? ` (${t('ook')}: ${d.streetAlternative})` : '')],
      [t('Huisnummer'), nummer], [t('Postcode'), d.postcode],
      [t('Plaats'), d.city + (d.cityAlternative ? ` (${t('ook')}: ${d.cityAlternative})` : '')],
      [t('Gemeente'), d.municipality],
      [isNl() ? t('Provincie') : t('Regio'), (d.province || '') + (d.provinceAlternative ? ` (${t('ook')}: ${d.provinceAlternative})` : '')],
    ];
    if (isNl()) rijen.push([t('Soort'), [d.addressType, (d.purposes || []).join(', '), d.surfaceArea ? d.surfaceArea + ' m²' : ''].filter(Boolean).join(' · ')]);
    if (d.latitude != null) rijen.push([t('Coördinaten'), `${d.latitude.toFixed(6)}, ${d.longitude.toFixed(6)}`]);
    const waarschuwing = d.houseNumberAddition === null && (d.houseNumberAdditions || []).length
      ? `<div class="melding ruimte-onder">${esc(t('Kies een toevoeging: {0}', d.houseNumberAdditions.map(x => x || t('(geen)')).join(', ')))}</div>` : '';
    $('uitkomst').innerHTML = waarschuwing +
      `<p class="adres">${esc(d.street)} ${esc(nummer)}<br>${esc(pc)}  ${esc(d.city)}</p>` +
      `<dl class="resultaat">${rijen.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v || '–')}</dd>`).join('')}</dl>`;
  }

  function vulToevoegingen(select, lijst, gekozen) {
    const opties = (lijst || []);
    select.innerHTML = opties.length > 1 || (opties.length === 1 && opties[0] !== '')
      ? opties.map(x => `<option value="${esc(x)}"${x === gekozen ? ' selected' : ''}>${esc(x || t('(geen)'))}</option>`).join('')
      : '<option value="">–</option>';
    select.disabled = select.options.length <= 1;
  }

  // ---- Tabs
  for (const [tab, paneel] of [['tab-straat', 'paneel-straat'], ['tab-postcode', 'paneel-postcode']]) {
    $(tab).addEventListener('click', () => {
      for (const x of ['tab-straat', 'tab-postcode']) $(x).setAttribute('aria-selected', String(x === tab));
      $('paneel-straat').hidden = paneel !== 'paneel-straat';
      $('paneel-postcode').hidden = paneel !== 'paneel-postcode';
      toonAdres(null);
    });
  }

  // ---- Eén zoekveld
  const soortTekst = { address: t('adres'), street: t('straat'), city: t('plaats') };
  const alles = $('alles');
  function zetCursor(pos) { alles.focus(); alles.setSelectionRange(pos, pos); }
  const adresPad = s => `${voorvoegsel()}/postcode/${encodeURIComponent(s.postcode)}/${s.houseNumber}${s.houseNumberAddition ? '/' + encodeURIComponent(s.houseNumberAddition) : ''}`;
  autocomplete({
    invoer: alles, lijst: $('alles-lijst'), hint: $('alles-hint'), minimaal: 2, standaardHint: $('alles-hint').textContent,
    zoek: (q, signal) => roep(`${voorvoegsel()}/suggest?q=${encodeURIComponent(q)}&limit=10`, signal),
    toon: (s, q) => `<span>${markeer(s.label, q.replace(/[0-9]+/g, '').trim().split(/\s+/).sort((a, b) => b.length - a.length)[0] || '')}</span>` +
                    `<span class="neven">${esc(soortTekst[s.type] || s.type)}${s.type !== 'city' && s.province ? ' · ' + esc(s.province) : ''}</span>`,
    kies: async s => {
      if (s.type === 'address') {
        alles.value = s.label;
        const res = await roep(adresPad(s));
        toonAdres(res);
        if (res.ok && res.data.houseNumberAddition === null && (res.data.houseNumberAdditions || []).length)
          $('alles-hint').textContent = t('Typ een toevoeging achter het huisnummer, bijv. {0}', res.data.houseNumberAdditions.filter(Boolean).slice(0, 3).join(', '));
      } else if (s.type === 'street' && s.postcode && isNl()) {
        alles.value = s.postcode + ' ';
        zetCursor(alles.value.length);
        $('alles-hint').textContent = t('{0}, {1}: typ nog het huisnummer.', s.street, s.city);
      } else if (s.type === 'street') {
        alles.value = `${s.street}  ${s.city}`;
        zetCursor(s.street.length + 1);
        $('alles-hint').textContent = t('Typ het huisnummer achter {0}.', s.street);
      } else {
        alles.value = s.city + ' ';
        zetCursor(alles.value.length);
        $('alles-hint').textContent = t('Typ nu de straat in {0}.', s.city);
      }
    },
  });

  // ---- Plaats → straat → huisnummer (Nederland)
  let plaats = null, straat = null;

  autocomplete({
    invoer: $('plaats'), lijst: $('plaats-lijst'), hint: $('plaats-hint'), minimaal: 2,
    zoek: (q, signal) => roep(`/places?q=${encodeURIComponent(q)}&limit=10`, signal),
    toon: (p, q) => `<span>${markeer(p.city, q)}${p.cityAlternative ? ` <span class="neven">(${markeer(p.cityAlternative, q)})</span>` : ''}</span>` +
                    `<span class="neven">${esc(p.municipality || '')}, ${esc(p.province || '')}</span>`,
    kies: p => {
      plaats = p; straat = null;
      $('plaats').value = p.city;
      $('plaats-hint').textContent = t('Gemeente {0}, {1} · code {2}', p.municipality, p.province, p.cityCode);
      $('straat').disabled = false; $('straat').value = ''; $('straat').placeholder = t('Begin met typen, bijv. Binnenhof'); $('straat').focus();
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

  // ---- Postcode + huisnummer (elk land; de server controleert het formaat)
  let pcTimer;
  async function zoekOpPostcode(toevoeging) {
    const pc = $('p-postcode').value.trim().toUpperCase();
    const nr = $('p-nummer').value.trim();
    const geldig = isNl() ? /^[1-9][0-9]{3} ?[A-Z]{2}$/.test(pc) : pc.replace(/[^0-9]/g, '').length >= 4;
    if (!geldig || !/^[1-9][0-9]{0,5}[\p{L}0-9 /-]{0,10}$/u.test(nr)) return;
    const res = await roep(`${voorvoegsel()}/postcode/${encodeURIComponent(isNl() ? pc.replace(/\s+/g, '') : pc)}/${encodeURIComponent(nr)}${toevoeging ? '/' + encodeURIComponent(toevoeging) : ''}`);
    toonAdres(res);
    if (res.ok) vulToevoegingen($('p-toevoeging'), res.data.houseNumberAdditions, res.data.houseNumberAddition ?? toevoeging);
    else vulToevoegingen($('p-toevoeging'), []);
  }
  for (const id of ['p-postcode', 'p-nummer'])
    $(id).addEventListener('input', () => { clearTimeout(pcTimer); pcTimer = setTimeout(() => zoekOpPostcode(''), 300); });
  $('p-toevoeging').addEventListener('change', () => zoekOpPostcode($('p-toevoeging').value));

  await laadLanden();
  if (!landen.length) toonStatus();
})();
