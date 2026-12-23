// A boy can be marked as living outside the church area. The servant sets the
// flag from the add/edit form, and every list of boys shows him in a different
// colour so he stands out at a glance.
export const OUT_OF_AREA_LABEL = "خارج المنطقة";
export const OUT_OF_AREA_HINT = "ساكن بره منطقة الكنيسة";

export function isOutOfArea(person) {
  return person?.outOfArea === true;
}

export function outOfAreaClass(person, base = "") {
  const name = String(base || "").trim();
  if (!isOutOfArea(person)) return name;
  return name ? `${name} is-out-of-area` : "is-out-of-area";
}

export function outOfAreaNameClass(person, base = "") {
  const name = String(base || "").trim();
  if (!isOutOfArea(person)) return name;
  return name ? `${name} out-of-area-name` : "out-of-area-name";
}
