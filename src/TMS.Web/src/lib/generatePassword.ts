const UPPERCASE_CHARS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
const LOWERCASE_CHARS = "abcdefghijklmnopqrstuvwxyz";
const DIGIT_CHARS = "0123456789";
const ALL_CHARS = UPPERCASE_CHARS + LOWERCASE_CHARS + DIGIT_CHARS;
const PASSWORD_LENGTH = 16;

function pickRandomIndex(maxExclusive: number, randomValue: number): number {
  return randomValue % maxExclusive;
}

export function generateTempPassword(): string {
  const randomValues = new Uint32Array(PASSWORD_LENGTH + PASSWORD_LENGTH);
  crypto.getRandomValues(randomValues);

  const chars: string[] = [
    UPPERCASE_CHARS[pickRandomIndex(UPPERCASE_CHARS.length, randomValues[0])],
    LOWERCASE_CHARS[pickRandomIndex(LOWERCASE_CHARS.length, randomValues[1])],
    DIGIT_CHARS[pickRandomIndex(DIGIT_CHARS.length, randomValues[2])]
  ];

  for (let i = 3; i < PASSWORD_LENGTH; i++) {
    chars.push(ALL_CHARS[pickRandomIndex(ALL_CHARS.length, randomValues[i])]);
  }

  // Fisher-Yates shuffle using CSPRNG values so required character classes are not fixed at index 0-2
  for (let i = chars.length - 1; i > 0; i--) {
    const swapIndex = pickRandomIndex(i + 1, randomValues[PASSWORD_LENGTH + i]);
    const temp = chars[i];
    chars[i] = chars[swapIndex];
    chars[swapIndex] = temp;
  }

  return chars.join("");
}
