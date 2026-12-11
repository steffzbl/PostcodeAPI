// Beheerpagina PostcodeAPI: inloggen, eerste beheerder, API-sleutels, gebruikers, logboek en updates.
// Alles wat de server teruggeeft wordt ge-escaped voordat het in de pagina komt.
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const tijd = t => t ? new Date(t).toLocaleString('nl-NL', { dateStyle: 'short', timeStyle: 'short' }) : '–';
  const datum = t => t ? new Date(t).toLocaleDateString('nl-NL') : '–';
  const getal = n => Number(n ?? 0).toLocaleString('nl-NL');
  const melding = (doel, tekst, soort = '') => { $(doel).innerHTML = tekst ? `<div class="melding ${soort} ruimte-boven">${esc(tekst)}</div>` : ''; };
  let ik = null;

  async function api(pad, methode = 'GET', body) {
    const res = await fetch('/beheer/api' + pad, {
      method: methode,
      credentials: 'same-origin',
      headers: { 'X-Beheer': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
    const data = await res.json().catch(() => null);
    if (res.status === 401 && ik) { location.reload(); throw new Error('Niet meer ingelogd.'); }
    if (!res.ok) throw new Error(data?.message || `Fout ${res.status}`);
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
    catch (e) { $('kop-tekst').textContent = 'API niet bereikbaar: ' + e.message; return; }
    if (s.instellen) { $('paneel-instellen').hidden = false; $('i-code').focus(); return; }
    if (!s.ingelogd) { $('paneel-inloggen').hidden = false; $('l-naam').focus(); return; }
    ik = s;
    if (terug()) return;
    $('kopnav').hidden = false;
    $('wie').textContent = `${s.naam} (${s.rol})`;
    $('w-naam').value = s.naam;
    $('paneel-account').hidden = false;
    if (s.rol !== 'beheerder') { $('kop-tekst').textContent = 'Je kunt de testpagina gebruiken en hier je wachtwoord wijzigen.'; return; }
    for (const p of ['updates', 'sleutels', 'gebruikers', 'logboek']) $('paneel-' + p).hidden = false;
    $('voorbeeld').textContent =
      `curl -H "X-Api-Key: pc_…" ${location.origin}/postcode/2513AA/1\n\n` +
      `# PowerShell\nInvoke-RestMethod ${location.origin}/postcode/2513AA/1 -Headers @{ 'X-Api-Key' = 'pc_…' }`;
    await Promise.all([laadUpdates(), laadSleutels(), laadGebruikers(), laadLogboek()]);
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

  // ---- Updates
  function tekenUpdates(d) {
    const st = d.status;
    if (!st) { $('updates').innerHTML = `<p class="hint">Nog niet gecontroleerd (versie ${esc(d.versie)}).</p>`; return; }
    const sw = st.software, db = st.database;
    const kort = s => s ? esc(s.slice(0, 7)) : '–';
    const swStatus = sw.fout ? ['let-op', esc(sw.fout)]
      : sw.updateBeschikbaar === true ? ['let-op', 'Nieuwe versie beschikbaar']
      : sw.updateBeschikbaar === false ? ['', 'Up-to-date'] : ['let-op', 'Eigen versie onbekend (zelf gebouwd?)'];
    const dbStatus = db.fout ? ['let-op', esc(db.fout)]
      : db.updateBeschikbaar ? ['let-op', 'Nieuwe BAG-stand beschikbaar'] : ['', 'Up-to-date'];
    $('updates').innerHTML =
      `<div class="update-kaart"><h3>Software (Docker-image)</h3>
        <p class="status ${swStatus[0]}">${swStatus[1]}</p>
        <dl><dt>draait</dt><dd class="mono">${kort(sw.versie === 'onbekend' ? null : sw.versie)}${sw.gebouwd ? ' · ' + esc(tijd(sw.gebouwd)) : ''}</dd>
            <dt>nieuwste</dt><dd class="mono">${kort(sw.nieuwste)}${sw.nieuwsteDatum ? ' · ' + esc(tijd(sw.nieuwsteDatum)) : ''}</dd>
            ${sw.nieuwsteBericht ? `<dt>wijziging</dt><dd>${esc(sw.nieuwsteBericht)}</dd>` : ''}</dl>
        ${sw.updateBeschikbaar ? `<p class="klein ruimte-boven">Bijwerken: in de compose-plugin van OMV <b>Pull</b> en daarna <b>Up</b>
          (of <code>docker compose pull &amp;&amp; docker compose up -d</code>). De database blijft staan.</p>` : ''}
      </div>
      <div class="update-kaart"><h3>Database (BAG)</h3>
        <p class="status ${dbStatus[0]}">${dbStatus[1]}</p>
        <dl><dt>geladen</dt><dd>${esc(db.geladen ? tijd(db.geladen) : 'niets of onbekend')}${db.aantal ? ' · ' + getal(db.aantal) + ' adressen' : ''}</dd>
            <dt>bij PDOK</dt><dd>${esc(db.nieuwste ? tijd(db.nieuwste) : '–')}</dd></dl>
        ${db.updateBeschikbaar ? `<p class="klein ruimte-boven">Bijwerken: <code>docker compose run --rm lader bijwerken --verwijder-na-laden</code>
          (± 7,8 GB download; de API blijft werken en schakelt pas na controle over).</p>` : ''}
      </div>`;
    $('updates-tijd').textContent = 'Laatst gecontroleerd: ' + tijd(st.gecontroleerd);
  }
  async function laadUpdates() {
    try { tekenUpdates(await api('/updates')); } catch (err) { $('updates').innerHTML = `<div class="melding">${esc(err.message)}</div>`; }
  }
  $('updates-nu').addEventListener('click', async e => {
    e.target.disabled = true;
    $('updates-tijd').textContent = 'Bezig…';
    try { tekenUpdates(await api('/updates', 'POST')); }
    catch (err) { $('updates-tijd').textContent = err.message; }
    finally { e.target.disabled = false; }
  });

  // ---- API-sleutels
  async function laadSleutels() {
    const lijst = await api('/sleutels');
    const nu = Date.now();
    $('sleutels').innerHTML = lijst.length ? lijst.map(s => {
      const verlopen = s.verloopt && new Date(s.verloopt).getTime() <= nu;
      const status = s.ingetrokken ? '<span class="label uit">ingetrokken</span>'
        : verlopen ? '<span class="label uit">verlopen</span>' : '<span class="label actief">actief</span>';
      const beperk = [s.toegestaneIps ? 'IP: ' + esc(s.toegestaneIps) : '', s.perMinuut ? esc(s.perMinuut) + '/min' : '',
                      s.verloopt ? 'tot ' + esc(datum(s.verloopt)) : ''].filter(Boolean).join('<br>') || '<span class="klein">geen</span>';
      return `<tr><td>${esc(s.naam)}</td><td class="mono">${esc(s.voorvoegsel)}…</td><td>${status}</td><td>${beperk}</td>
        <td>${getal(s.aantal)}<br><span class="klein">${esc(tijd(s.laatstGebruikt))}</span></td>
        <td>${esc(datum(s.aangemaakt))}<br><span class="klein">${esc(s.aangemaaktDoor || '')}</span></td>
        <td class="acties">${s.ingetrokken ? '' : `<button class="knop mini stil" data-intrekken="${s.id}">intrekken</button>`}
          <button class="knop mini gevaar" data-verwijder-sleutel="${s.id}">verwijderen</button></td></tr>`;
    }).join('') : '<tr><td colspan="7" class="klein">Nog geen sleutels.</td></tr>';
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
        `<div class="melding let-op ruimte-boven">Kopieer de sleutel nu: hij wordt niet opnieuw getoond.</div>
         <div class="sleutel-nieuw"><div class="code" id="k-nieuw">${esc(r.sleutel)}</div>
         <button class="knop" type="button" id="k-kopieer">kopieer</button></div>`;
      $('k-kopieer').addEventListener('click', async () => {
        try {
          await navigator.clipboard.writeText(r.sleutel);           // alleen over https of localhost
          $('k-kopieer').textContent = 'gekopieerd';
        } catch {
          const bereik = document.createRange();
          bereik.selectNodeContents($('k-nieuw'));
          getSelection().removeAllRanges();
          getSelection().addRange(bereik);
          $('k-kopieer').textContent = 'geselecteerd: Ctrl+C';
        }
      });
      await Promise.all([laadSleutels(), laadLogboek()]);
    } catch (err) { melding('k-uitkomst', err.message); }
  });
  $('sleutels').addEventListener('click', async e => {
    const intrekken = e.target.dataset.intrekken, weg = e.target.dataset.verwijderSleutel;
    try {
      if (intrekken && confirm('Deze sleutel intrekken? Systemen die hem gebruiken krijgen direct 401.')) await api(`/sleutels/${+intrekken}/intrekken`, 'POST');
      else if (weg && confirm('Deze sleutel definitief verwijderen (ook uit de lijst)?')) await api(`/sleutels/${+weg}`, 'DELETE');
      else return;
      $('k-uitkomst').innerHTML = '';
      await Promise.all([laadSleutels(), laadLogboek()]);
    } catch (err) { melding('k-uitkomst', err.message); }
  });

  // ---- Gebruikers
  async function laadGebruikers() {
    const lijst = await api('/gebruikers');
    $('gebruikers').innerHTML = lijst.map(g => `<tr><td>${esc(g.naam)}${g.naam === ik.naam ? ' <span class="klein">(jij)</span>' : ''}</td>
      <td><span class="label ${g.rol === 'beheerder' ? 'actief' : 'grijs'}">${esc(g.rol)}</span></td>
      <td>${esc(datum(g.aangemaakt))}</td><td>${esc(tijd(g.laatstIngelogd))}</td>
      <td class="acties"><button class="knop mini stil" data-wachtwoord="${g.id}" data-naam="${esc(g.naam)}">wachtwoord</button>
        ${g.naam === ik.naam ? '' : `<button class="knop mini gevaar" data-verwijder-gebruiker="${g.id}" data-naam="${esc(g.naam)}">verwijderen</button>`}</td></tr>`).join('');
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
        const nieuw = prompt(`Nieuw wachtwoord voor ${naam} (minstens 12 tekens). Bestaande sessies van ${naam} worden beëindigd.`);
        if (!nieuw) return;
        await api(`/gebruikers/${+wachtwoord}/wachtwoord`, 'POST', { wachtwoord: nieuw });
        melding('g-uitkomst', `Wachtwoord van ${naam} ingesteld.`, 'ok');
      } else if (verwijderGebruiker && confirm(`Gebruiker ${naam} verwijderen?`)) {
        await api(`/gebruikers/${+verwijderGebruiker}`, 'DELETE');
        melding('g-uitkomst', `${naam} verwijderd.`, 'ok');
      } else return;
      await Promise.all([laadGebruikers(), laadLogboek()]);
    } catch (err) { melding('g-uitkomst', err.message); }
  });

  // ---- Logboek
  async function laadLogboek() {
    const lijst = await api('/logboek');
    $('logboek').innerHTML = lijst.length ? lijst.map(r => `<tr><td class="mono">${esc(tijd(r.tijd))}</td><td>${esc(r.wie || '–')}</td>
      <td class="mono">${esc(r.ip || '')}</td><td>${esc(r.actie)}</td><td>${esc(r.details || '')}</td></tr>`).join('')
      : '<tr><td colspan="5" class="klein">Leeg.</td></tr>';
  }

  start();
})();
