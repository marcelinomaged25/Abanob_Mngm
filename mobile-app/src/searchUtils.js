const ARABIC_DIACRITICS_RE = /[\u0610-\u061A\u064B-\u065F\u0670\u06D6-\u06ED\u0640]/g;
const SEPARATORS_RE = /[-_/\\.,،؛:()[\]{}]+/g;

export function normalizeDigits(value) {
  return String(value ?? "")
    .replace(/[\u0660-\u0669]/g, (digit) => String(digit.charCodeAt(0) - 0x0660))
    .replace(/[\u06F0-\u06F9]/g, (digit) => String(digit.charCodeAt(0) - 0x06f0));
}

export function normalizeArabic(value) {
  return normalizeDigits(value)
    .replace(ARABIC_DIACRITICS_RE, "")
    .replace(/[إأآٱ]/g, "ا");
}

export function normalizeSearchText(value) {
  return normalizeArabic(value)
    .replace(/[ىي]/g, "ي")
    .replace(/[ةه]/g, "ه")
    .replace(/ؤ/g, "و")
    .replace(/ئ/g, "ي")
    .replace(SEPARATORS_RE, " ")
    .replace(/\s+/g, " ")
    .trim()
    .toLocaleLowerCase("ar");
}

export function normalizePhoneDigits(value) {
  return normalizeDigits(value).replace(/\D+/g, "");
}

function tokenize(normalizedText) {
  return normalizedText ? normalizedText.split(" ").filter(Boolean) : [];
}

function stripAlPrefix(word) {
  return word.length > 3 && word.startsWith("ال") ? word.slice(2) : word;
}

function wordStartsWithToken(word, token) {
  if (!token) return false;
  if (word.startsWith(token)) return true;
  const bareWord = stripAlPrefix(word);
  if (bareWord !== word && bareWord.startsWith(token)) return true;
  const bareToken = stripAlPrefix(token);
  if (bareToken !== token && bareWord.startsWith(bareToken)) return true;
  return false;
}

/**
 * Matches query tokens against distinct word prefixes in `words`.
 * Returns { matched, inOrder, startsAtFirstWord, exactWords } or null.
 */
function matchTokensToWords(words, tokens) {
  if (!tokens.length) {
    return { matched: true, inOrder: true, startsAtFirstWord: true, exactWords: 0 };
  }
  if (!words.length || tokens.length > words.length) return null;

  // First try ordered greedy matching (prefers words appearing in the same sequence as the query).
  let searchFrom = 0;
  let orderedMatch = true;
  let firstMatchIndex = -1;
  let exactWords = 0;

  for (let t = 0; t < tokens.length; t += 1) {
    const token = tokens[t];
    let foundIndex = -1;
    for (let w = searchFrom; w < words.length; w += 1) {
      if (wordStartsWithToken(words[w], token)) {
        foundIndex = w;
        break;
      }
    }
    if (foundIndex === -1) {
      orderedMatch = false;
      break;
    }
    if (t === 0) firstMatchIndex = foundIndex;
    if (words[foundIndex] === token || stripAlPrefix(words[foundIndex]) === stripAlPrefix(token)) {
      exactWords += 1;
    }
    searchFrom = foundIndex + 1;
  }

  if (orderedMatch) {
    return {
      matched: true,
      inOrder: true,
      startsAtFirstWord: firstMatchIndex === 0,
      exactWords,
    };
  }

  // Fallback: allow out-of-order tokens (e.g., "جرجس ابانوب" for "أبانوب جرجس"),
  // still requiring each token to match the start of a distinct word.
  if (tokens.length === 1) return null;

  const used = new Array(words.length).fill(false);
  let unorderedExact = 0;
  const backtrack = (tokenIndex) => {
    if (tokenIndex === tokens.length) return true;
    const token = tokens[tokenIndex];
    for (let w = 0; w < words.length; w += 1) {
      if (used[w] || !wordStartsWithToken(words[w], token)) continue;
      used[w] = true;
      const isExact = words[w] === token || stripAlPrefix(words[w]) === stripAlPrefix(token);
      if (isExact) unorderedExact += 1;
      if (backtrack(tokenIndex + 1)) return true;
      if (isExact) unorderedExact -= 1;
      used[w] = false;
    }
    return false;
  };

  if (backtrack(0)) {
    return {
      matched: true,
      inOrder: false,
      startsAtFirstWord: used[0],
      exactWords: unorderedExact,
    };
  }

  return null;
}

/**
 * Scores how well `text` matches `query` using word-prefix matching.
 * Returns 0 if there is no match, or a positive relevance score (higher is better).
 */
export function scoreTextMatch(text, query, options = {}) {
  const normalizedQuery = normalizeSearchText(query);
  if (!normalizedQuery) return 1;

  const normalizedText = normalizeSearchText(text);
  if (!normalizedText) return 0;

  if (normalizedText === normalizedQuery) return 1000;

  const tokens = tokenize(normalizedQuery);
  const words = tokenize(normalizedText);
  const tokenMatch = matchTokensToWords(words, tokens);

  if (tokenMatch) {
    let score = 600;
    if (normalizedText.startsWith(normalizedQuery)) {
      score = 900;
    } else if (tokenMatch.inOrder && tokenMatch.startsAtFirstWord) {
      score = 800;
    } else if (tokenMatch.inOrder) {
      score = 700;
    } else if (tokenMatch.startsAtFirstWord) {
      score = 650;
    }
    score += Math.min(tokenMatch.exactWords * 15, 60);
    return score;
  }

  // Handle compound Arabic names written with/without spaces (e.g. "عبدالمسيح" vs "عبد المسيح").
  const compactQuery = normalizedQuery.replace(/\s+/g, "");
  if (compactQuery.length >= 3) {
    const compactText = normalizedText.replace(/\s+/g, "");
    if (compactText === compactQuery) return 950;
    if (compactText.startsWith(compactQuery)) return 550;

    // Also allow compound token starting at any word boundary in the text.
    for (let start = 1; start < words.length; start += 1) {
      let joined = "";
      for (let end = start; end < words.length && joined.length < compactQuery.length; end += 1) {
        joined += words[end];
      }
      if (joined.startsWith(compactQuery)) return 500;
    }
  }

  // Optional substring fallback (e.g. for hymns/titles where users may search an interior word root).
  if (options.allowSubstring && compactQuery.length >= 3 && normalizedText.includes(normalizedQuery)) {
    return 300;
  }

  return 0;
}

export function searchMatches(text, query, options = {}) {
  return scoreTextMatch(text, query, options) > 0;
}

function scorePhoneMatch(phone, queryDigits) {
  if (!queryDigits || queryDigits.length < 2) return 0;
  const digits = normalizePhoneDigits(phone);
  if (!digits) return 0;
  if (digits === queryDigits) return 900;
  if (digits.startsWith(queryDigits)) return 750;
  // Allow matching local Egyptian mobile without leading 0 or last 4+ digits.
  if (digits.startsWith(`0${queryDigits}`)) return 720;
  if (queryDigits.length >= 3 && digits.endsWith(queryDigits)) return 680;
  if (queryDigits.length >= 4 && digits.includes(queryDigits)) return 620;
  return 0;
}

function scoreGroupMatch(group, normalizedQuery) {
  if (!group || !normalizedQuery) return 0;
  const normalizedGroup = normalizeSearchText(group);
  if (!normalizedGroup) return 0;
  const strippedQuery = normalizedQuery.replace(/^(?:جروب|مجموعه)\s+/, "").trim();
  if (!strippedQuery) return 0;
  if (normalizedGroup === strippedQuery) return 520;
  if (!/^\d+$/.test(strippedQuery) && scoreTextMatch(normalizedGroup, strippedQuery) > 0) {
    return 460;
  }
  return 0;
}

/**
 * Scores a person/row across explicitly opted-in fields so that:
 * - Name matches ALWAYS outrank secondary fields (phone, group, servant, address).
 * - Secondary text fields (servant, address) never pollute 1-2 character name searches
 *   unless explicitly appropriate.
 */
export function scorePersonMatch(person, query, options = {}) {
  const normalizedQuery = normalizeSearchText(query);
  if (!normalizedQuery) return 1;

  const {
    includePhone = false,
    includeGroup = false,
    includeServant = false,
    includeAddress = false,
  } = options;

  let bestScore = 0;

  const nameScore = scoreTextMatch(person?.name, normalizedQuery);
  if (nameScore > 0) {
    bestScore = Math.max(bestScore, nameScore + 1000);
  }

  if (includePhone) {
    const queryDigits = normalizePhoneDigits(query);
    if (queryDigits.length >= 2) {
      const phone1Score = scorePhoneMatch(person?.phone1, queryDigits);
      const phone2Score = scorePhoneMatch(person?.phone2, queryDigits);
      const bestPhone = Math.max(phone1Score, phone2Score);
      if (bestPhone > 0) {
        bestScore = Math.max(bestScore, bestPhone);
      }
    }
  }

  if (includeGroup) {
    const groupScore = scoreGroupMatch(person?.group, normalizedQuery);
    if (groupScore > 0) {
      bestScore = Math.max(bestScore, groupScore);
    }
  }

  // Require at least 3 characters for secondary text fields (servant, address)
  // so typing 1-2 letters like "ا" or "اب" for a person's name does not flood results
  // with every kid assigned to that servant or living in a street starting with "أبو...".
  const compactQueryLength = normalizedQuery.replace(/\s+/g, "").length;

  if (includeServant && person?.servant && compactQueryLength >= 3) {
    const servantScore = scoreTextMatch(person.servant, normalizedQuery);
    if (servantScore > 0) {
      bestScore = Math.max(bestScore, Math.round(servantScore * 0.45));
    }
  }

  if (includeAddress && person?.address && compactQueryLength >= 3) {
    const addressScore = scoreTextMatch(person.address, normalizedQuery);
    if (addressScore > 0) {
      bestScore = Math.max(bestScore, Math.round(addressScore * 0.35));
    }
  }

  return bestScore;
}

/**
 * Filters and ranks an array of people/rows by relevance.
 * Preserves original order when query is empty or scores tie.
 */
export function filterAndRankPeople(items, query, options = {}) {
  const list = Array.isArray(items) ? items : [];
  const normalizedQuery = normalizeSearchText(query);
  if (!normalizedQuery) return list;

  const scored = [];
  for (let index = 0; index < list.length; index += 1) {
    const item = list[index];
    const score = scorePersonMatch(item, normalizedQuery, options);
    if (score > 0) {
      scored.push({ item, score, index });
    }
  }

  scored.sort((a, b) => b.score - a.score || a.index - b.index);
  return scored.map((entry) => entry.item);
}

/**
 * Filters and ranks an array of items by a text extractor (e.g. hymns, books, etc.).
 */
export function filterAndRankByText(items, query, getText, options = {}) {
  const list = Array.isArray(items) ? items : [];
  const normalizedQuery = normalizeSearchText(query);
  if (!normalizedQuery) return list;

  const scored = [];
  for (let index = 0; index < list.length; index += 1) {
    const item = list[index];
    const score = scoreTextMatch(getText(item), normalizedQuery, options);
    if (score > 0) {
      scored.push({ item, score, index });
    }
  }

  scored.sort((a, b) => b.score - a.score || a.index - b.index);
  return scored.map((entry) => entry.item);
}
