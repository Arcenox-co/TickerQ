// tq-text: small text helpers for scripts. A library is a single file that defines globals; this one
// defines `tqText`. Scripts list it under Libraries and then call tqText.formatMoney(...) etc.
(function (root) {
  'use strict';

  function slugify(text) {
    return String(text)
      .normalize('NFKD')
      .replace(/[̀-ͯ]/g, '')
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '');
  }

  function titleCase(text) {
    return String(text)
      .toLowerCase()
      .replace(/(^|[\s-])([a-z])/g, (match, boundary, letter) => boundary + letter.toUpperCase());
  }

  function pad(value, width, character) {
    let text = String(value);
    while (text.length < width) text = (character || '0') + text;
    return text;
  }

  function formatMoney(amount, currency) {
    const sign = amount < 0 ? '-' : '';
    const cents = Math.round(Math.abs(amount) * 100);
    const whole = Math.floor(cents / 100);
    const grouped = String(whole).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
    return `${sign}${grouped}.${pad(cents % 100, 2)} ${currency || ''}`.trim();
  }

  root.tqText = Object.freeze({ slugify, titleCase, pad, formatMoney, version: '1.0.0' });
})(globalThis);
