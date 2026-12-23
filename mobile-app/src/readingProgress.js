// The boy report counts reading against what the plan expects by today: one chapter a
// day from the start date, capped at the whole New Testament. Before the plan starts the
// API sends no expected count, and the report falls back to the full plan.
export const READING_PLAN_CHAPTERS = 260;

export function readingPlanTotal(expectedChapters, planChapters = READING_PLAN_CHAPTERS) {
  const expected = Number(expectedChapters);
  if (!Number.isFinite(expected) || expected <= 0) return planChapters;
  return Math.min(planChapters, Math.floor(expected));
}
