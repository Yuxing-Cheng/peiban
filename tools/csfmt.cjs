// Whitespace-only C# formatter. Usage: node tools/csfmt.cjs [--check] file.cs ...
//  1. one statement per line, block braces break lines (split());
//  2. every line is re-indented from the brackets open at its start (layout());
//  3. lines over WIDTH are broken after the commas of their outermost bracket group, or before
//     a top-level + && || (wrap()).
// String and char literals and comments are never touched, and a file is not written unless the
// result differs from the source in whitespace only. --check writes nothing and fails when a
// file is not formatted.
const fs = require('fs');
const WIDTH = 120;

function split(src) {
  const out = [];
  let i = 0;
  const n = src.length;
  // Stack entries: {type:'block'|'init', parens:number}
  const stack = [{ type: 'block', parens: 0 }];
  let lastSig = ''; // last significant token text (identifier/keyword or punctuation)
  let lastSigEnd = -1; // index in src after last significant token
  const lineHasContent = () => {
    for (let k = out.length - 1; k >= 0; k--) {
      const piece = out[k];
      const nl = piece.lastIndexOf('\n');
      const tail = nl >= 0 ? piece.slice(nl + 1) : piece;
      if (tail.trim()) return true;
      if (nl >= 0) return false;
    }
    return false;
  };
  const newline = () => out.push('\n');
  const peek = from => {
    let k = from;
    while (k < n && (src[k] === ' ' || src[k] === '\t')) k++;
    return k;
  };
  const followedByBreak = from => {
    const k = peek(from);
    return k >= n || src[k] === '\r' || src[k] === '\n' || src.startsWith('//', k) || src.startsWith('/*', k);
  };
  const nextSignificant = from => {
    let k = from;
    while (k < n && /\s/.test(src[k])) k++;
    return k;
  };
  const wordAt = k => {
    const m = /^[A-Za-z_][A-Za-z0-9_]*/.exec(src.slice(k, k + 40));
    return m ? m[0] : '';
  };
  // Is the '{' at the current position a code block (vs. an initializer / anonymous object)?
  function isBlock() {
    if (lastSig === ')') {
      // new Type(args){...} is an initializer; method/if/using/catch(...) { is a block.
      let k = lastSigEnd - 1,
        level = 0;
      for (; k >= 0; k--) {
        const c = src[k];
        if (c === ')') level++;
        else if (c === '(') {
          level--;
          if (level === 0) break;
        }
      }
      let j = k - 1;
      while (j >= 0 && /[\s\w.<>,\[\]]/.test(src[j])) j--;
      const before = src.slice(j + 1, k);
      return !/(^|[^\w])new\s*[\w.<>,\[\]\s]*$/.test(before) && !/(^|[^\w])new$/.test(before.trim());
    }
    if (['else', 'try', 'finally', 'do', 'catch', 'delegate', 'get', 'set', 'unchecked', 'checked', '=>'].includes(lastSig))
      return true;
    // class/struct declarations: look back to the previous statement boundary.
    let k = lastSigEnd - 1;
    while (k >= 0 && !';{}'.includes(src[k])) k--;
    const head = src.slice(k + 1, lastSigEnd);
    return /\b(class|struct|interface|enum|namespace)\b/.test(head) && !/[=(]/.test(head.replace(/\[[^\]]*\]/g, ''));
  }

  while (i < n) {
    const c = src[i];
    if (src.startsWith('//', i)) {
      const e = src.indexOf('\n', i);
      const end = e < 0 ? n : e;
      out.push(src.slice(i, end));
      i = end;
      continue;
    }
    if (src.startsWith('/*', i)) {
      const e = src.indexOf('*/', i + 2);
      const end = e < 0 ? n : e + 2;
      out.push(src.slice(i, end));
      i = end;
      continue;
    }
    // Verbatim string @"..." ("" escapes a quote)
    if (c === '@' && src[i + 1] === '"') {
      let k = i + 2;
      while (k < n) {
        if (src[k] === '"') {
          if (src[k + 1] === '"') k += 2;
          else break;
        } else k++;
      }
      out.push(src.slice(i, k + 1));
      i = k + 1;
      lastSig = '"';
      lastSigEnd = i;
      continue;
    }
    // Regular string or char literal with backslash escapes
    if (c === '"' || c === "'") {
      let k = i + 1;
      while (k < n && src[k] !== c) {
        if (src[k] === '\\') k += 2;
        else if (src[k] === '\n') throw new Error('Unterminated literal at ' + i);
        else k++;
      }
      out.push(src.slice(i, k + 1));
      i = k + 1;
      lastSig = c;
      lastSigEnd = i;
      continue;
    }
    if (/\s/.test(c)) {
      out.push(c);
      i++;
      continue;
    }
    if (/[A-Za-z_]/.test(c)) {
      const w = wordAt(i);
      out.push(w);
      i += w.length;
      lastSig = w;
      lastSigEnd = i;
      continue;
    }
    if (c === '=' && src[i + 1] === '>') {
      out.push('=>');
      i += 2;
      lastSig = '=>';
      lastSigEnd = i;
      continue;
    }
    const top = stack[stack.length - 1];
    if (c === '(') top.parens++;
    if (c === ')') top.parens--;
    if (c === '{') {
      const block = isBlock();
      const after = nextSignificant(i + 1);
      if (block && src[after] === '}') {
        // Empty block stays inline: catch{}
        out.push(src.slice(i, after + 1));
        i = after + 1;
        lastSig = '}';
        lastSigEnd = i;
        if (!followedByBreak(i) && !isContinuation(i)) newline();
        continue;
      }
      stack.push({ type: block ? 'block' : 'init', parens: 0 });
      out.push('{');
      i++;
      lastSig = '{';
      lastSigEnd = i;
      if (block && !followedByBreak(i)) newline();
      continue;
    }
    if (c === '}') {
      const closing = stack.pop();
      if (closing.type === 'block' && lineHasContent()) newline();
      out.push('}');
      i++;
      lastSig = '}';
      lastSigEnd = i;
      if (closing.type === 'block' && !followedByBreak(i) && !isContinuation(i)) newline();
      continue;
    }
    if (c === ';') {
      out.push(';');
      i++;
      lastSig = ';';
      lastSigEnd = i;
      if (top.type === 'block' && top.parens === 0 && !followedByBreak(i)) {
        const k = nextSignificant(i);
        if (src[k] !== '}') newline();
      }
      continue;
    }
    out.push(c);
    i++;
    lastSig = c;
    lastSigEnd = i;
  }
  return out.join('');

  // After a closing brace, keep `}else`, `}catch`, `}finally`, `}while`, `});`, `},` and `})` together.
  function isContinuation(from) {
    const k = nextSignificant(from);
    if (')],;.'.includes(src[k])) return true;
    return ['else', 'catch', 'finally', 'while'].includes(wordAt(k));
  }
}

// Tokens with the whitespace that came before each: {text, kind, lines (newlines before), gap}.
const OPERATORS = ['=>', '&&', '||', '++', '--', '+=', '-=', '*=', '/=', '==', '!=', '<=', '>=', '??', '?.', '<<'];
function tokenize(src) {
  const tokens = [];
  let i = 0;
  const n = src.length;
  let lines = 0,
    gap = '';
  const push = (text, kind) => {
    tokens.push({ text, kind, lines, gap });
    lines = 0;
    gap = '';
  };
  while (i < n) {
    const c = src[i];
    if (c === '\n') {
      lines++;
      gap = '';
      i++;
      continue;
    }
    if (c === '\r' || c === ' ' || c === '\t' || c === '﻿') {
      if (c !== '\r' && c !== '﻿') gap += c;
      i++;
      continue;
    }
    if (src.startsWith('//', i) || (c === '#' && lines + (tokens.length ? 0 : 1) > 0)) {
      const e = src.indexOf('\n', i);
      const end = e < 0 ? n : e;
      push(src.slice(i, end).replace(/\s+$/, ''), 'line');
      i = end;
      continue;
    }
    if (src.startsWith('/*', i)) {
      const e = src.indexOf('*/', i + 2);
      const end = e < 0 ? n : e + 2;
      push(src.slice(i, end), 'comment');
      i = end;
      continue;
    }
    if (c === '@' && src[i + 1] === '"') {
      let k = i + 2;
      while (k < n) {
        if (src[k] === '"') {
          if (src[k + 1] === '"') k += 2;
          else break;
        } else k++;
      }
      push(src.slice(i, k + 1), 'string');
      i = k + 1;
      continue;
    }
    if (c === '"' || c === "'") {
      let k = i + 1;
      while (k < n && src[k] !== c) k += src[k] === '\\' ? 2 : 1;
      push(src.slice(i, k + 1), 'string');
      i = k + 1;
      continue;
    }
    const word = /^[A-Za-z0-9_@]+/.exec(src.slice(i, i + 80));
    if (word) {
      push(word[0], 'word');
      i += word[0].length;
      continue;
    }
    const op = OPERATORS.find(o => src.startsWith(o, i));
    push(op || c, 'punct');
    i += (op || c).length;
  }
  return { tokens, bom: src.startsWith('﻿'), tail: lines > 0 };
}

const OPEN = { '(': ')', '[': ']', '{': '}' };
const CLOSE = new Set([')', ']', '}']);
const LEADING = new Set(['+', '&&', '||', '?', ':', '.', '??', '?.']);
const TRAILING = new Set(['=', '+', '&&', '||', '=>', '+=', '??']);

// Lines of tokens with their indentation level.
function layout(tokens) {
  const rows = [];
  const open = []; // row index of each open bracket
  let row = null;
  let labels = new Set(); // rows that are `case x:` / `default:` labels
  tokens.forEach((t, index) => {
    if (index === 0 || t.lines > 0) {
      // Leading closers leave before the level is taken.
      let k = index,
        depth = open.length;
      while (k < tokens.length && tokens[k].kind === 'punct' && CLOSE.has(tokens[k].text) && (k === index || tokens[k].lines === 0)) {
        depth--;
        k++;
      }
      let level = new Set(open.slice(0, Math.max(0, depth))).size;
      const previous = rows.length ? rows[rows.length - 1] : null;
      if (previous && t.kind !== 'line' && t.kind !== 'comment') {
        const last = previous.tokens.filter(x => x.kind !== 'line' && x.kind !== 'comment').pop();
        const lead = t.kind === 'punct' && LEADING.has(t.text) && !(t.text === ':' && labels.has(rows.length - 1));
        const trail = last && last.kind === 'punct' && TRAILING.has(last.text);
        // Only when the break did not also open a bracket (that already indents).
        if ((lead || trail) && level === previous.level && !(last && OPEN[last.text])) level++;
        else if ((lead || trail) && previous.continued && level === previous.level - 1) level++;
        row = { tokens: [], level, blank: t.lines > 1, continued: lead || trail };
      } else row = { tokens: [], level, blank: t.lines > 1, continued: false };
      rows.push(row);
      if (t.kind === 'word' && (t.text === 'case' || t.text === 'default')) labels.add(rows.length - 1);
    }
    row.tokens.push(t);
    if (t.kind === 'punct') {
      if (OPEN[t.text]) open.push(rows.length - 1);
      else if (CLOSE.has(t.text)) open.pop();
    }
  });
  return rows;
}

function render(rows, eol, bom) {
  const lines = [];
  for (const r of rows) {
    if (r.blank && lines.length) lines.push('');
    let text = '    '.repeat(r.level);
    r.tokens.forEach((t, i) => (text += (i ? t.gap : '') + t.text));
    lines.push(text);
  }
  return (bom ? '﻿' : '') + lines.join(eol) + eol;
}
const width = r => 4 * r.level + r.tokens.reduce((n, t, i) => n + (i ? t.gap.length : 0) + t.text.length, 0);

// Marks new line breaks in one over-long row. Returns true when it changed something.
function wrap(r) {
  const ts = r.tokens;
  // Bracket groups that open and close on this row, outermost first, with their top-level commas.
  const stack = [];
  const groups = [];
  let angle = 0;
  ts.forEach((t, i) => {
    if (t.kind !== 'punct') return;
    if (OPEN[t.text]) stack.push({ start: i, commas: [], depth: stack.length });
    else if (CLOSE.has(t.text)) {
      const g = stack.pop();
      if (g) {
        g.end = i;
        groups.push(g);
      }
    } else if (t.text === '<' && isGeneric(ts, i)) angle++;
    else if (t.text === '>' && angle > 0) angle--;
    else if (t.text === ',' && angle === 0 && stack.length) stack[stack.length - 1].commas.push(i);
  });
  const usable = groups.filter(g => g.commas.length > 0 && g.end - g.start > 2).sort((a, b) => a.depth - b.depth || b.end - b.start - (a.end - a.start));
  if (usable.length) {
    const g = usable[0];
    ts[g.start + 1].lines = 1;
    for (const c of g.commas) if (ts[c + 1] && ts[c + 1].lines === 0) ts[c + 1].lines = 1;
    ts[g.end].lines = 1;
    return true;
  }
  // No group to open: break before + && || outside every bracket of this row.
  let depth = 0,
    changed = false;
  for (let i = 1; i < ts.length; i++) {
    const t = ts[i];
    if (t.kind !== 'punct') continue;
    if (OPEN[t.text]) depth++;
    else if (CLOSE.has(t.text)) depth--;
    else if (depth <= 0 && (t.text === '&&' || t.text === '||' || t.text === '+') && binary(ts[i - 1]) && t.lines === 0) {
      t.lines = 1;
      changed = true;
    }
  }
  return changed;
}
const binary = prev => prev.kind === 'word' || prev.kind === 'string' || (prev.kind === 'punct' && CLOSE.has(prev.text));
// `<` opens a type argument list when only type-like tokens follow up to its `>`.
function isGeneric(ts, i) {
  let depth = 0;
  for (let k = i; k < ts.length && k < i + 40; k++) {
    const t = ts[k];
    if (t.text === '<') depth++;
    else if (t.text === '>') {
      if (--depth === 0) return true;
    } else if (!(t.kind === 'word' || [',', '.', '[', ']', '?'].includes(t.text))) return false;
  }
  return false;
}

function format(src) {
  const eol = /\r\n/.test(src) && !/[^\r]\n/.test(src) ? '\r\n' : '\n';
  const { tokens, bom } = tokenize(split(src));
  let rows = layout(tokens);
  for (let pass = 0; pass < 8; pass++) {
    let changed = false;
    for (const r of rows) if (width(r) > WIDTH && wrap(r)) changed = true;
    if (!changed) break;
    rows = layout(tokens);
  }
  return render(rows, eol, bom);
}

const args = process.argv.slice(2);
const check = args[0] === '--check';
let failed = false;
for (const file of check ? args.slice(1) : args) {
  const original = fs.readFileSync(file, 'utf8');
  const formatted = format(original);
  if (formatted.replace(/\s/g, '') !== original.replace(/\s/g, '')) throw new Error('Non-whitespace change in ' + file);
  if (format(formatted) !== formatted) throw new Error('Formatting is not stable for ' + file);
  const lines = formatted.split('\n');
  const long = lines.filter(l => l.length > WIDTH).length;
  if (check) {
    if (formatted !== original) {
      console.log('not formatted: ' + file);
      failed = true;
    }
    continue;
  }
  if (formatted !== original) fs.writeFileSync(file, formatted);
  console.log(file, 'lines', original.split('\n').length, '->', lines.length, 'over ' + WIDTH + ':', long);
}
if (failed) process.exit(1);
