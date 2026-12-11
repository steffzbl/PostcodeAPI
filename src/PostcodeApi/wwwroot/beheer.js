// Beheerpagina PostcodeAPI: inloggen, eerste beheerder, databases per land, instellingen, API-sleutels, gebruikers,
// logboek en updates. Alles wat de server teruggeeft wordt ge-escaped voordat het in de pagina komt.
(async () => {
  'use strict';
  await I18n.klaar;
  const t = I18n.t;
  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const tijd = x => x ? new Date(x).toLocaleString(I18n.locale, { dateStyle: 'short', timeStyle: 'short' }) : '–';
  const datum = x => x ? new Date(x).toLocaleDateString(I18n.locale) : '–';
  const getal = n => Number(n ?? 0).toLocaleString(I18n.locale);
  const bytes = n => {
    if (n == null) return '–';
    const eenheden = ['B', 'KB', 'MB', 'GB', 'TB'];
    let i = 0, v = Number(n);
    while (v >= 1024 && i < eenheden.length - 1) { v /= 1024; i++; }
    return v.toLocaleString(I18n.locale, { maximumFractionDigits: v < 10 && i > 0 ? 1 : 0 }) + ' ' + eenheden[i];
  };
  // Een brondatum is JJJJ-MM-DD of een volledige tijd (Last-Modified van het bronbestand)
  const bronDatum = s => !s ? '–' : /^\d{4}-\d{2}-\d{2}$/.test(s) ? datum(s + 'T12:00:00') : tijd(s);
  const melding = (doel, tekst, soort = '') => { $(doel).innerHTML = tekst ? `<div class="melding ${soort} ruimte-boven">${esc(t(tekst))}</div>` : ''; };
  let ik = null;

  async function api(pad, methode = 'GET', body) {
    const res = await fetch('/beheer/api' + pad, {
      method: methode,
      credentials: 'same-origin',
      headers: { 'X-Beheer': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
    const data = await res.json().catch(() => null);
    if (res.status === 401 && ik) { location.reload(); throw new Error(t('Niet meer ingelogd.')); }
    if (!res.ok) throw new Error(t(data?.message || `Fout ${res.status}`));
    return data;
  }

  function terug() {
    // Alleen naar vaste plekken terug, nooit naar een adres uit de URL.
    if (new URLSearchParams(location.search).get('terug') === 'zoeken') { location.replace('/'); return true; }
    return false;
  }

  // ---- Start: welk scherm?
  async function start() {
    let s;
    try { s = await api('/start'); }
    catch (e) { $('kop-tekst').textContent = t('API niet bereikbaar: {0}', e.message); return; }
    if (s.instellen) { $('paneel-instellen').hidden = false; $('i-code').focus(); return; }
    if (!s.ingelogd) { $('paneel-inloggen').hidden = false; $('l-naam').focus(); return; }
    ik = s;
    if (terug()) return;
    $('kopnav').hidden = false;
    $('wie').textContent = `${s.naam} (${t(s.rol)})`;
    $('w-naam').value = s.naam;
    $('paneel-account').hidden = false;
    if (s.rol !== 'beheerder') { $('kop-tekst').textContent = t('Je kunt de testpagina gebruiken en hier je wachtwoord wijzigen.'); return; }
    for (const p of ['updates', 'databases', 'instellingen', 'sleutels', 'gebruikers', 'logboek']) $('paneel-' + p).hidden = false;
    $('voorbeeld').textContent =
      `curl -H "X-Api-Key: pc_…" ${location.origin}/postcode/2513AA/1\n` +
      `curl -H "X-Api-Key: pc_…" ${location.origin}/be/postcode/1000/1\n\n` +
      `# PowerShell\nInvoke-RestMethod ${location.origin}/postcode/2513AA/1 -Headers @{ 'X-Api-Key' = 'pc_…' }`;
    $('api-voorbeeld').textContent =
      `curl -H "X-Api-Key: pc_…" ${location.origin}/databases\n` +
      `curl -X POST -H "X-Api-Key: pc_…" -H "Content-Type: application/json" -d '{"force":false}' ${location.origin}/databases/nl/update\n` +
      `curl -H "X-Api-Key: pc_…" ${location.origin}/databases/tasks/42`;
    await Promise.all([laadUpdates(), laadDatabases(), laadSleutels(), laadGebruikers(), laadLogboek()]);
  }

  // ---- Eerste beheerder
  $('form-instellen').addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await api('/instellen', 'POST', { code: $('i-code').value, naam: $('i-naam').value.trim(), wachtwoord: $('i-wachtwoord').value });
      location.reload();
    } catch (err) { melding('i-fout', err.message); }
  });

  // ---- Inloggen / uitloggen
  $('form-inloggen').addEventListener('submit', async e => {
    e.preventDefault();
    const knop = e.submitter; if (knop) knop.disabled = true;
    try {
      await api('/inloggen', 'POST', { naam: $('l-naam').value.trim(), wachtwoord: $('l-wachtwoord').value });
      $('l-wachtwoord').value = '';
      if (!terug()) location.reload();
    } catch (err) { melding('l-fout', err.message); $('l-wachtwoord').select(); }
    finally { if (knop) knop.disabled = false; }
  });
  $('uitloggen').addEventListener('click', async () => {
    await api('/uitloggen', 'POST').catch(() => {});
    location.replace('/beheer');
  });

  // ---- Eigen wachtwoord
  $('form-wachtwoord').addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await api('/wachtwoord', 'POST', { huidig: $('w-huidig').value, nieuw: $('w-nieuw').value });
      $('w-huidig').value = $('w-nieuw').value = '';
      melding('w-uitkomst', 'Wachtwoord gewijzigd. Andere sessies van jou zijn uitgelogd.', 'ok');
    } catch (err) { melding('w-uitkomst', err.message); }
  });

  // ---- Updates (software; de databases staan in hun eigen blok)
  function tekenUpdates(d) {
    const st = d.status;
    if (!st) { $('updates').innerHTML = `<p class="hint">${esc(t('Nog niet gecontroleerd (versie {0}).', d.versie))}</p>`; return; }
    const sw = st.software;
    const kort = s => s ? esc(s.slice(0, 7)) : '–';
    const swStatus = sw.fout ? ['let-op', esc(t(sw.fout))]
      : sw.updateBeschikbaar === true ? ['let-op', esc(t('Nieuwe versie beschikbaar'))]
      : sw.updateBeschikbaar === false ? ['', esc(t('Up-to-date'))] : ['let-op', esc(t('Eigen versie onbekend (zelf gebouwd?)'))];
    $('updates').innerHTML =
      `<div class="update-kaart"><h3>${esc(t('Software (Docker-image)'))}</h3>
        <p class="status ${swStatus[0]}">${swStatus[1]}</p>
        <dl><dt>${esc(t('draait'))}</dt><dd class="mono">${kort(sw.versie === 'onbekend' ? null : sw.versie)}${sw.gebouwd ? ' · ' + esc(tijd(sw.gebouwd)) : ''}</dd>
            <dt>${esc(t('nieuwste'))}</dt><dd class="mono">${kort(sw.nieuwste)}${sw.nieuwsteDatum ? ' · ' + esc(tijd(sw.nieuwsteDatum)) : ''}</dd>
            ${sw.nieuwsteBericht ? `<dt>${esc(t('wijziging'))}</dt><dd>${esc(sw.nieuwsteBericht)}</dd>` : ''}</dl>
        ${sw.updateBeschikbaar ? `<p class="klein ruimte-boven">${esc(t('Bijwerken: in de compose-plugin van OMV Pull en daarna Up (of docker compose pull && docker compose up -d). De database blijft staan.'))}</p>` : ''}
      </div>`;
    $('updates-tijd').textContent = t('Laatst gecontroleerd: {0}', tijd(st.gecontroleerd));
  }
  async function laadUpdates() {
    try { tekenUpdates(await api('/updates')); } catch (err) { $('updates').innerHTML = `<div class="melding">${esc(err.message)}</div>`; }
  }
  $('updates-nu').addEventListener('click', async e => {
    e.target.disabled = true;
    $('updates-tijd').textContent = t('Bezig…');
    try { tekenUpdates(await api('/updates', 'POST')); }
    catch (err) { $('updates-tijd').textContent = err.message; }
    finally { e.target.disabled = false; }
  });

  // ---- Databases
  const dagen = () => [1, 2, 3, 4, 5, 6, 7].map(d => new Date(2024, 0, d).toLocaleDateString(I18n.locale, { weekday: 'long' }));  // 1-1-2024 = maandag
  const maanden = () => [...Array(12)].map((_, m) => new Date(2024, m, 1).toLocaleDateString(I18n.locale, { month: 'long' }));
  const uur = u => `${String(u).padStart(2, '0')}:00`;
  const statusLabel = {
    wacht: ['grijs', 'wacht'], bezig: ['actief', 'bezig'], annuleren: ['uit', 'stopt…'],
    klaar: ['actief', 'klaar'], fout: ['uit', 'fout'], geannuleerd: ['grijs', 'geannuleerd'],
  };
  const soortTekst = { laden: 'laden', verwijderen: 'verwijderen', controleren: 'controleren' };

  function planningTekst(p) {
    if (!p || p.frequentie === 'uit') return t('uit');
    const tekst = {
      week: () => t('elke {0} om {1}', dagen()[p.dag - 1], uur(p.uur)),
      maand: () => t('elke maand op de {0}e om {1}', p.dag, uur(p.uur)),
      kwartaal: () => t('elk kwartaal op de {0}e om {1}', p.dag, uur(p.uur)),
      jaar: () => t('elk jaar op {0} {1} om {2}', p.dag, maanden()[p.maand - 1], uur(p.uur)),
    }[p.frequentie];
    return tekst ? tekst() : p.frequentie;
  }

  function taakCel(taak) {
    if (!taak) return '<span class="klein">–</span>';
    const [kleur, tekst] = statusLabel[taak.status] || ['grijs', taak.status];
    const loopt = taak.status === 'wacht' || taak.status === 'bezig';
    return `<span class="label ${kleur}">${esc(t(soortTekst[taak.soort] || taak.soort))}: ${esc(t(tekst))}</span>
      <div class="voortgang">${esc(taak.voortgang || '')}</div>
      <div class="klein">${esc(tijd(taak.klaar || taak.gestart || taak.aangemaakt))}${taak.door ? ' · ' + esc(taak.door) : ''}</div>
      <button class="knop mini stil" data-log="${taak.id}" data-titel="${esc(taak.land)} #${taak.id}">${esc(t('log'))}</button>
      ${loopt ? `<button class="knop mini gevaar" data-annuleer="${taak.id}">${esc(t('stoppen'))}</button>` : ''}`;
  }

  let databases = [], vernieuwTimer, openLog = null;
  function tekenDatabases(d) {
    databases = d.databases;
    const s = d.schijf;
    $('dienst').innerHTML = s.dienstActief
      ? `<span class="status">${esc(t('Lader-dienst actief'))}${s.dienstVersie ? ` <span class="mono">(${esc(s.dienstVersie.slice(0, 7))})</span>` : ''}</span>`
      : `<span class="status uit">${esc(t('Lader-dienst niet actief: laden, bijwerken en de planning wachten tot hij draait (docker compose up -d lader).'))}</span>`;
    $('databases').innerHTML = databases.map(db => {
      const loopt = db.taak && ['wacht', 'bezig', 'annuleren'].includes(db.taak.status);
      const geladen = db.geladen
        ? `${getal(db.aantal)} ${esc(t('adressen'))}<br><span class="klein">${esc(t('bron {0}', bronDatum(db.bronDatum)))} · ${esc(t('geladen {0}', tijd(db.geladenOp)))}</span>`
        : `<span class="label grijs">${esc(t('niet geladen'))}</span><br><span class="klein">${esc(t('± {0} download, ± {1} in de database', bytes(db.indicatieDownload), bytes(db.indicatieDatabase)))}</span>`;
      const bron = `<a href="${esc(db.bronUrl)}" target="_blank" rel="noopener noreferrer">${esc(db.bron)}</a><br><span class="klein">${esc(db.licentie)}</span>
        <br><span class="klein">${esc(t('nieuwste: {0}', bronDatum(db.nieuwste)))}</span>
        ${db.updateBeschikbaar ? `<br><span class="label let-op">${esc(t('update beschikbaar'))}</span>` : ''}
        ${db.controleFout ? `<br><span class="klein" title="${esc(db.controleFout)}">${esc(t('controle mislukt'))}</span>` : ''}`;
      const grootte = db.geladen || db.download
        ? `${esc(bytes(db.grootte))}${db.download ? `<br><span class="klein">+ ${esc(bytes(db.download))} ${esc(t('downloads'))}</span>` : ''}` : '–';
      const planning = `${esc(planningTekst(db.planning))}
        ${db.planning.volgende && db.planning.frequentie !== 'uit' ? `<br><span class="klein">${esc(t('volgende: {0}', tijd(db.planning.volgende)))}</span>` : ''}
        <br><button class="knop mini stil" data-plannen="${esc(db.code)}">${esc(t('plannen'))}</button>`;
      const acties = loopt ? '' : db.geladen
        ? `<button class="knop mini" data-laden="${esc(db.code)}">${esc(t(db.updateBeschikbaar ? 'bijwerken' : 'opnieuw laden'))}</button>
           <button class="knop mini gevaar" data-verwijder-db="${esc(db.code)}" data-naam="${esc(db.naam)}">${esc(t('verwijderen'))}</button>`
        : `<button class="knop mini" data-laden="${esc(db.code)}">${esc(t('downloaden en laden'))}</button>`;
      return `<tr><td><b>${esc(db.naam)}</b> <span class="klein mono">${esc(db.code)}</span>${db.voorbeeld ? `<br><span class="klein">${esc(t('bijv. {0}', db.voorbeeld))}</span>` : ''}</td>
        <td>${geladen}</td><td>${bron}</td><td>${grootte}</td><td>${planning}</td><td>${taakCel(db.taak)}</td><td class="acties">${acties}</td></tr>`;
    }).join('');
    tekenSchijf(s);
    tekenInstellingen(d.instellingen);
    const actief = databases.some(db => db.taak && ['wacht', 'bezig', 'annuleren'].includes(db.taak.status))
      || (s.controleTaak && ['wacht', 'bezig'].includes(s.controleTaak.status));
    clearTimeout(vernieuwTimer);
    vernieuwTimer = setTimeout(laadDatabases, actief ? 4000 : 30000);
    if (openLog) toonLog(openLog.id, openLog.titel);
  }

  function tekenSchijf(s) {
    const geladen = databases.filter(db => db.geladen || db.download);
    if (s.totaal == null) {
      $('schijf').innerHTML = `<p class="hint">${esc(t('Nog geen gegevens van de lader-dienst.'))}</p>`;
      return;
    }
    const dbTotaal = s.database || 0, dl = s.downloads || 0;
    const anders = Math.max(0, (s.gebruikt || 0) - dbTotaal - dl);
    const pct = n => (100 * n / s.totaal).toFixed(2) + '%';
    $('schijf').innerHTML =
      `<div class="balk" role="img" aria-label="${esc(t('{0} van {1} in gebruik', bytes(s.gebruikt), bytes(s.totaal)))}">
         <span class="db" data-breedte="${pct(dbTotaal)}"></span><span class="dl" data-breedte="${pct(dl)}"></span><span class="anders" data-breedte="${pct(anders)}"></span></div>
       <p class="klein legenda"><i class="db"></i>${esc(t('databases'))}<i class="dl"></i>${esc(t('downloads'))}<i class="anders"></i>${esc(t('overig'))}</p>
       <dl>
         <dt>${esc(t('totaal'))}</dt><dd>${esc(bytes(s.totaal))}</dd>
         <dt>${esc(t('in gebruik'))}</dt><dd>${esc(bytes(s.gebruikt))}</dd>
         <dt>${esc(t('vrij'))}</dt><dd>${esc(bytes(s.vrij))}</dd>
         <dt class="ruimte-boven">&nbsp;</dt><dd></dd>
         ${geladen.map(db => `<dt>${esc(db.naam)}</dt><dd>${esc(bytes(db.grootte))}${db.download ? ` + ${esc(bytes(db.download))}` : ''}</dd>`).join('')}
         <dt>${esc(t('beheer (sleutels, logboek)'))}</dt><dd>${esc(bytes(s.beheer))}</dd>
         <dt>${esc(t('database totaal'))}</dt><dd class="kop">${esc(bytes(dbTotaal))}</dd>
       </dl>
       <p class="klein ruimte-boven">${esc(t('Bijgewerkt {0}. Schijf van de datamap van de lader; de database kan op dezelfde schijf staan.', tijd(s.bijgewerkt)))}</p>`;
    // Inline style-attributen blokkeert de CSP; via het DOM mag het wel
    for (const el of $('schijf').querySelectorAll('[data-breedte]')) el.style.width = el.dataset.breedte;
  }

  async function laadDatabases() {
    try { tekenDatabases(await api('/databases')); }
    catch (err) {
      melding('d-uitkomst', err.message);
      clearTimeout(vernieuwTimer);
      vernieuwTimer = setTimeout(laadDatabases, 30000);
    }
  }

  async function toonLog(id, titel) {
    openLog = { id, titel };
    $('taak-details').hidden = false;
    $('taak-titel').textContent = t('Log van taak {0}', titel);
    try {
      const r = await api(`/taken/${+id}/log`);
      const pre = $('taak-log');
      const onderaan = pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 20;
      pre.textContent = r.log || '–';
      if (onderaan) pre.scrollTop = pre.scrollHeight;
    } catch (err) { $('taak-log').textContent = err.message; }
  }

  $('databases').addEventListener('click', async e => {
    const k = e.target.dataset;
    try {
      if (k.laden) {
        const db = databases.find(x => x.code === k.laden);
        const forceer = db?.geladen && !db.updateBeschikbaar;
        if (!db?.geladen && !confirm(t('{0} downloaden en laden? Ongeveer {1} download en {2} in de database.', db.naam, bytes(db.indicatieDownload), bytes(db.indicatieDatabase)))) return;
        if (forceer && !confirm(t('{0} opnieuw laden, ook als de bron niet nieuwer is?', db.naam))) return;
        const r = await api(`/databases/${encodeURIComponent(k.laden)}/laden`, 'POST', { forceer });
        melding('d-uitkomst', t('Taak {0} staat klaar voor de lader-dienst.', r.id), 'ok');
        toonLog(r.id, `${k.laden} #${r.id}`);
      } else if (k.verwijderDb) {
        if (!confirm(t('De database van {0} verwijderen? De API geeft voor dit land daarna 404 tot hij opnieuw geladen is.', k.naam))) return;
        const r = await api(`/databases/${encodeURIComponent(k.verwijderDb)}/verwijderen`, 'POST');
        melding('d-uitkomst', t('Taak {0} staat klaar voor de lader-dienst.', r.id), 'ok');
      } else if (k.annuleer) {
        await api(`/taken/${+k.annuleer}/annuleren`, 'POST');
      } else if (k.log) {
        await toonLog(+k.log, k.titel);
        $('taak-details').open = true;
        return;
      } else if (k.plannen) {
        openPlanning(k.plannen);
        return;
      } else return;
      await Promise.all([laadDatabases(), laadLogboek()]);
    } catch (err) { melding('d-uitkomst', err.message); }
  });

  $('d-controleer').addEventListener('click', async e => {
    e.target.disabled = true;
    try {
      await api('/databases/controleren', 'POST');
      melding('d-uitkomst', 'De lader-dienst controleert de bronnen; de nieuwste datums verschijnen zo in de tabel.', 'ok');
      await laadDatabases();
    } catch (err) { melding('d-uitkomst', err.message); }
    finally { e.target.disabled = false; }
  });

  // ---- Planning
  let planningLand = null;
  function vulPlanningKeuzes() {
    const f = $('p-frequentie').value, dag = $('p-dag').value;
    $('p-dag').innerHTML = f === 'week'
      ? dagen().map((d, i) => `<option value="${i + 1}">${esc(d)}</option>`).join('')
      : [...Array(28)].map((_, i) => `<option value="${i + 1}">${i + 1}</option>`).join('');
    if ([...$('p-dag').options].some(o => o.value === dag)) $('p-dag').value = dag;
    $('p-dag-wrap').hidden = $('p-uur-wrap').hidden = f === 'uit';
    $('p-maand-wrap').hidden = f !== 'jaar';
    $('p-uitleg').textContent = {
      uit: t('Niet automatisch bijwerken.'),
      week: t('Elke week op deze dag.'),
      maand: t('Elke maand op deze dag (1 t/m 28, zodat het in elke maand bestaat).'),
      kwartaal: t('In januari, april, juli en oktober op deze dag.'),
      jaar: t('Eén keer per jaar op deze datum.'),
    }[f] + (f === 'uit' ? '' : ' ' + t('De lader downloadt alleen als de bron nieuwer is dan wat er geladen is.'));
  }
  function openPlanning(code) {
    const db = databases.find(x => x.code === code);
    if (!db) return;
    planningLand = code;
    $('p-titel').textContent = t('Automatisch bijwerken: {0}', db.naam);
    $('p-maand').innerHTML = maanden().map((m, i) => `<option value="${i + 1}">${esc(m)}</option>`).join('');
    $('p-uur').innerHTML = [...Array(24)].map((_, u) => `<option value="${u}">${uur(u)}</option>`).join('');
    $('p-frequentie').value = db.planning.frequentie;
    vulPlanningKeuzes();
    $('p-dag').value = String(db.planning.dag);
    $('p-maand').value = String(db.planning.maand);
    $('p-uur').value = String(db.planning.uur);
    $('p-fout').innerHTML = '';
    $('planning-dialoog').showModal();
  }
  $('p-frequentie').addEventListener('change', vulPlanningKeuzes);
  $('form-planning').addEventListener('submit', async e => {
    if (e.submitter?.value !== 'opslaan') return;
    e.preventDefault();
    try {
      await api(`/databases/${encodeURIComponent(planningLand)}/planning`, 'POST', {
        frequentie: $('p-frequentie').value, dag: +$('p-dag').value, maand: +$('p-maand').value, uur: +$('p-uur').value,
      });
      $('planning-dialoog').close();
      await Promise.all([laadDatabases(), laadLogboek()]);
    } catch (err) { melding('p-fout', err.message); }
  });

  // ---- Instellingen
  let instellingenGetekend = false;
  function tekenInstellingen(s) {
    if (instellingenGetekend || !s) return;      // niet overschrijven terwijl iemand aan het kiezen is
    instellingenGetekend = true;
    $('s-taal').innerHTML = `<option value="">${esc(t('standaard uit de compose ({0})', s.talen[s.taalStandaard] || s.taalStandaard))}</option>` +
      Object.entries(s.talen).map(([code, naam]) => `<option value="${esc(code)}">${esc(naam)}</option>`).join('');
    $('s-taal').value = s.taal || '';
    $('s-downloads').value = s.downloadsVerwijderen ? 'ja' : 'nee';
    $('s-api').value = s.apiDatabases || 'uit';
  }
  $('form-instellingen').addEventListener('submit', async e => {
    e.preventDefault();
    const taalVoor = I18n.taal;
    try {
      await api('/instellingen', 'POST', {
        taal: $('s-taal').value || null, downloadsVerwijderen: $('s-downloads').value === 'ja', apiDatabases: $('s-api').value,
      });
      melding('s-uitkomst', 'Instellingen opgeslagen.', 'ok');
      await laadLogboek();
      const nieuw = await fetch('/taal', { credentials: 'same-origin' }).then(r => r.json()).catch(() => null);
      if (nieuw && nieuw.taal !== taalVoor) location.reload();
    } catch (err) { melding('s-uitkomst', err.message); }
  });

  // ---- API-sleutels
  async function laadSleutels() {
    const lijst = await api('/sleutels');
    const nu = Date.now();
    $('sleutels').innerHTML = lijst.length ? lijst.map(s => {
      const verlopen = s.verloopt && new Date(s.verloopt).getTime() <= nu;
      const status = s.ingetrokken ? `<span class="label uit">${esc(t('ingetrokken'))}</span>`
        : verlopen ? `<span class="label uit">${esc(t('verlopen'))}</span>` : `<span class="label actief">${esc(t('actief'))}</span>`;
      const beperk = [s.toegestaneIps ? 'IP: ' + esc(s.toegestaneIps) : '', s.perMinuut ? esc(s.perMinuut) + '/min' : '',
                      s.verloopt ? esc(t('tot {0}', datum(s.verloopt))) : ''].filter(Boolean).join('<br>') || `<span class="klein">${esc(t('geen'))}</span>`;
      return `<tr><td>${esc(s.naam)}</td><td class="mono">${esc(s.voorvoegsel)}…</td><td>${status}</td><td>${beperk}</td>
        <td>${getal(s.aantal)}<br><span class="klein">${esc(tijd(s.laatstGebruikt))}</span></td>
        <td>${esc(datum(s.aangemaakt))}<br><span class="klein">${esc(s.aangemaaktDoor || '')}</span></td>
        <td class="acties">${s.ingetrokken ? '' : `<button class="knop mini stil" data-intrekken="${s.id}">${esc(t('intrekken'))}</button>`}
          <button class="knop mini gevaar" data-verwijder-sleutel="${s.id}">${esc(t('verwijderen'))}</button></td></tr>`;
    }).join('') : `<tr><td colspan="7" class="klein">${esc(t('Nog geen sleutels.'))}</td></tr>`;
  }
  $('form-sleutel').addEventListener('submit', async e => {
    e.preventDefault();
    const verloopt = $('k-verloopt').value ? new Date($('k-verloopt').value + 'T23:59:59').toISOString() : null;
    try {
      const r = await api('/sleutels', 'POST', {
        naam: $('k-naam').value.trim(), verloopt, toegestaneIps: $('k-ips').value.trim() || null,
        perMinuut: $('k-perminuut').value ? Number($('k-perminuut').value) : null,
      });
      $('form-sleutel').reset();
      $('k-uitkomst').innerHTML =
        `<div class="melding let-op ruimte-boven">${esc(t('Kopieer de sleutel nu: hij wordt niet opnieuw getoond.'))}</div>
         <div class="sleutel-nieuw"><div class="code" id="k-nieuw">${esc(r.sleutel)}</div>
         <button class="knop" type="button" id="k-kopieer">${esc(t('kopieer'))}</button></div>`;
      $('k-kopieer').addEventListener('click', async () => {
        try {
          await navigator.clipboard.writeText(r.sleutel);           // alleen over https of localhost
          $('k-kopieer').textContent = t('gekopieerd');
        } catch {
          const bereik = document.createRange();
          bereik.selectNodeContents($('k-nieuw'));
          getSelection().removeAllRanges();
          getSelection().addRange(bereik);
          $('k-kopieer').textContent = t('geselecteerd: Ctrl+C');
        }
      });
      await Promise.all([laadSleutels(), laadLogboek()]);
    } catch (err) { melding('k-uitkomst', err.message); }
  });
  $('sleutels').addEventListener('click', async e => {
    const intrekken = e.target.dataset.intrekken, weg = e.target.dataset.verwijderSleutel;
    try {
      if (intrekken && confirm(t('Deze sleutel intrekken? Systemen die hem gebruiken krijgen direct 401.'))) await api(`/sleutels/${+intrekken}/intrekken`, 'POST');
      else if (weg && confirm(t('Deze sleutel definitief verwijderen (ook uit de lijst)?'))) await api(`/sleutels/${+weg}`, 'DELETE');
      else return;
      $('k-uitkomst').innerHTML = '';
      await Promise.all([laadSleutels(), laadLogboek()]);
    } catch (err) { melding('k-uitkomst', err.message); }
  });

  // ---- Gebruikers
  async function laadGebruikers() {
    const lijst = await api('/gebruikers');
    $('gebruikers').innerHTML = lijst.map(g => `<tr><td>${esc(g.naam)}${g.naam === ik.naam ? ` <span class="klein">(${esc(t('jij'))})</span>` : ''}</td>
      <td><span class="label ${g.rol === 'beheerder' ? 'actief' : 'grijs'}">${esc(t(g.rol))}</span></td>
      <td>${esc(datum(g.aangemaakt))}</td><td>${esc(tijd(g.laatstIngelogd))}</td>
      <td class="acties"><button class="knop mini stil" data-wachtwoord="${g.id}" data-naam="${esc(g.naam)}">${esc(t('wachtwoord'))}</button>
        ${g.naam === ik.naam ? '' : `<button class="knop mini gevaar" data-verwijder-gebruiker="${g.id}" data-naam="${esc(g.naam)}">${esc(t('verwijderen'))}</button>`}</td></tr>`).join('');
  }
  $('form-gebruiker').addEventListener('submit', async e => {
    e.preventDefault();
    try {
      await api('/gebruikers', 'POST', { naam: $('g-naam').value.trim(), rol: $('g-rol').value, wachtwoord: $('g-wachtwoord').value });
      $('form-gebruiker').reset();
      melding('g-uitkomst', 'Gebruiker toegevoegd.', 'ok');
      await Promise.all([laadGebruikers(), laadLogboek()]);
    } catch (err) { melding('g-uitkomst', err.message); }
  });
  $('gebruikers').addEventListener('click', async e => {
    const { wachtwoord, verwijderGebruiker, naam } = e.target.dataset;
    try {
      if (wachtwoord) {
        const nieuw = prompt(t('Nieuw wachtwoord voor {0} (minstens 12 tekens). Bestaande sessies van {0} worden beëindigd.', naam));
        if (!nieuw) return;
        await api(`/gebruikers/${+wachtwoord}/wachtwoord`, 'POST', { wachtwoord: nieuw });
        melding('g-uitkomst', t('Wachtwoord van {0} ingesteld.', naam), 'ok');
      } else if (verwijderGebruiker && confirm(t('Gebruiker {0} verwijderen?', naam))) {
        await api(`/gebruikers/${+verwijderGebruiker}`, 'DELETE');
        melding('g-uitkomst', t('{0} verwijderd.', naam), 'ok');
      } else return;
      await Promise.all([laadGebruikers(), laadLogboek()]);
    } catch (err) { melding('g-uitkomst', err.message); }
  });

  // ---- Logboek
  async function laadLogboek() {
    const lijst = await api('/logboek');
    $('logboek').innerHTML = lijst.length ? lijst.map(r => `<tr><td class="mono">${esc(tijd(r.tijd))}</td><td>${esc(r.wie || '–')}</td>
      <td class="mono">${esc(r.ip || '')}</td><td>${esc(t(r.actie))}</td><td>${esc(r.details || '')}</td></tr>`).join('')
      : `<tr><td colspan="5" class="klein">${esc(t('Leeg.'))}</td></tr>`;
  }

  start();
})();
