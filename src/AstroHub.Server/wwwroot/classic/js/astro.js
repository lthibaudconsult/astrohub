// Low-precision astronomy, twin of AstroHub.Astronomy.Astro (C#). Degrees everywhere.
'use strict';
const Astro = (() => {
  const D2R = Math.PI / 180, R2D = 180 / Math.PI;
  const norm = (d) => ((d % 360) + 360) % 360;
  const jd = (date) => date.getTime() / 86400000 + 2440587.5;
  const gmst = (j) => { const T = (j - 2451545) / 36525; return norm(280.46061837 + 360.98564736629 * (j - 2451545) + 0.000387933 * T * T - T * T * T / 38710000); };
  const lst = (date, lon) => norm(gmst(jd(date)) + lon);

  function precess(ra, dec, date) {
    const T = (jd(date) - 2451545) / 36525;
    const zeta = (2306.2181 * T + 0.30188 * T * T) / 3600 * D2R, z = (2306.2181 * T + 1.09468 * T * T) / 3600 * D2R, th = (2004.3109 * T - 0.42665 * T * T) / 3600 * D2R;
    const r = ra * D2R, d = dec * D2R;
    const A = Math.cos(d) * Math.sin(r + zeta), B = Math.cos(th) * Math.cos(d) * Math.cos(r + zeta) - Math.sin(th) * Math.sin(d), C = Math.sin(th) * Math.cos(d) * Math.cos(r + zeta) + Math.cos(th) * Math.sin(d);
    return [norm((Math.atan2(A, B) + z) * R2D), Math.asin(Math.max(-1, Math.min(1, C))) * R2D];
  }

  // Alt/az from apparent RA/Dec given a precomputed local sidereal time (fast path for the sky map).
  function altazLst(ra, dec, lstDeg, lat) {
    const ha = (lstDeg - ra) * D2R, d = dec * D2R, l = lat * D2R;
    const sinAlt = Math.sin(d) * Math.sin(l) + Math.cos(d) * Math.cos(l) * Math.cos(ha);
    const alt = Math.asin(Math.max(-1, Math.min(1, sinAlt)));
    const az = Math.atan2(-Math.sin(ha) * Math.cos(d), Math.sin(d) * Math.cos(l) - Math.cos(d) * Math.sin(l) * Math.cos(ha));
    return [alt * R2D, norm(az * R2D)];
  }
  const altaz = (ra, dec, date, obs) => altazLst(ra, dec, lst(date, obs.longitude), obs.latitude);
  // J2000 object -> alt/az now (precession included)
  const altazJ2000 = (ra, dec, date, obs) => { const [r, d] = precess(ra, dec, date); return altaz(r, d, date, obs); };

  // Inverse: alt/az -> apparent RA/Dec (for the sky map pointer)
  function radec(alt, az, lstDeg, lat) {
    const a = alt * D2R, A = az * D2R, l = lat * D2R;
    const sinDec = Math.sin(a) * Math.sin(l) + Math.cos(a) * Math.cos(l) * Math.cos(A);
    const dec = Math.asin(Math.max(-1, Math.min(1, sinDec)));
    const ha = Math.atan2(-Math.sin(A) * Math.cos(a), Math.sin(a) * Math.cos(l) - Math.cos(a) * Math.sin(l) * Math.cos(A));
    return [norm(lstDeg - ha * R2D), dec * R2D];
  }

  function sun(date) {
    const n = jd(date) - 2451545, L = norm(280.46 + 0.9856474 * n), g = norm(357.528 + 0.9856003 * n) * D2R;
    const lam = (L + 1.915 * Math.sin(g) + 0.02 * Math.sin(2 * g)) * D2R, eps = (23.439 - 0.0000004 * n) * D2R;
    return [norm(Math.atan2(Math.cos(eps) * Math.sin(lam), Math.cos(lam)) * R2D), Math.asin(Math.sin(eps) * Math.sin(lam)) * R2D];
  }
  const sunAlt = (date, obs) => { const [r, d] = sun(date); return altaz(r, d, date, obs)[0]; };

  // Night around a date: local noon -> next local noon.
  function night(obs, ref = new Date()) {
    const noon = new Date(ref); noon.setHours(ref.getHours() < 12 ? -12 : 12, 0, 0, 0);
    const out = { start: noon, end: new Date(noon.getTime() + 86400000) };
    let prev = sunAlt(noon, obs);
    for (let t = noon.getTime() + 120000; t <= out.end.getTime(); t += 120000) {
      const d = new Date(t), a = sunAlt(d, obs), cross = (lv) => new Date(t - 120000 * (a - lv) / (a - prev));
      if (prev >= -0.833 && a < -0.833 && !out.sunset) out.sunset = cross(-0.833);
      if (prev >= -18 && a < -18 && !out.dusk) out.dusk = cross(-18);
      if (prev < -18 && a >= -18 && out.dusk && !out.dawn) out.dawn = cross(-18);
      if (prev < -0.833 && a >= -0.833 && out.sunset && !out.sunrise) out.sunrise = cross(-0.833);
      prev = a;
    }
    return out;
  }

  // Rise/transit/set above minAlt between two dates (5 min steps) + altitude samples for charts.
  function visibility(ra, dec, obs, from, to, minAlt = 0, step = 300000) {
    const [r, d] = precess(ra, dec, from);
    let rise = null, set = null, transit = null, max = -90, prev = null, up = 0, n = 0;
    const samples = [];
    for (let t = from.getTime(); t <= to.getTime(); t += step) {
      const a = altaz(r, d, new Date(t), obs)[0];
      samples.push([t, a]);
      if (a > max) { max = a; transit = new Date(t); }
      if (prev !== null && prev < minAlt && a >= minAlt && !rise) rise = new Date(t - step * (a - minAlt) / (a - prev));
      if (prev !== null && prev >= minAlt && a < minAlt) set = new Date(t - step * (a - minAlt) / (a - prev));
      if (a >= minAlt) up++; n++; prev = a;
    }
    return { rise, set, transit, max, samples, alwaysUp: up === n, neverUp: up === 0 };
  }

  // Human summary: horizon rise/transit/set over the whole day + max altitude during the dark night.
  function summary(ra, dec, obs, n) {
    const day = visibility(ra, dec, obs, n.start, n.end, 0, 900000);
    const dark = visibility(ra, dec, obs, n.dusk || n.sunset || n.start, n.dawn || n.sunrise || n.end, 0, 900000);
    const hh = (d) => d ? d.toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' }) : '—';
    const rs = day.alwaysUp ? 'circumpolaire' : day.neverUp ? 'ne se lève pas' : `lever ${hh(day.rise)} · coucher ${hh(day.set)}`;
    return { text: `max ${Math.max(0, dark.max).toFixed(0)}° la nuit · méridien ${hh(day.transit)} · ${rs}`, darkMax: dark.max, day, dark };
  }

  const fmtRa = (deg) => { const t = Math.round(norm(deg) / 15 * 3600); return `${String(Math.floor(t / 3600)).padStart(2, '0')}h${String(Math.floor(t % 3600 / 60)).padStart(2, '0')}m${String(t % 60).padStart(2, '0')}s`; };
  const fmtDec = (deg) => { const s = deg < 0 ? '−' : '+', t = Math.round(Math.abs(deg) * 3600); return `${s}${String(Math.floor(t / 3600)).padStart(2, '0')}°${String(Math.floor(t % 3600 / 60)).padStart(2, '0')}′${String(t % 60).padStart(2, '0')}″`; };
  const hhmm = (d) => d ? d.toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' }) : '—';

  return { D2R, R2D, norm, jd, lst, precess, altaz, altazLst, altazJ2000, radec, sun, sunAlt, night, visibility, summary, fmtRa, fmtDec, hhmm };
})();
