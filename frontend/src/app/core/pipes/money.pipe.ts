import { Pipe, PipeTransform } from '@angular/core';

const CURRENCY_MINOR_UNIT_EXPONENTS: Readonly<Record<string, number>> = {
  JPY: 0,
  KRW: 0,
  KWD: 3,
  BHD: 3,
};

/**
 * Formats integer minor units (e.g. 50000 USD -> "$500.00") via Intl.NumberFormat.
 * Never performs floating-point arithmetic on business amounts.
 */
@Pipe({
  name: 'money',
  standalone: true,
})
export class MoneyPipe implements PipeTransform {
  transform(amountMinorUnits: number | null | undefined, currency: string | null | undefined = 'USD'): string {
    if (amountMinorUnits === null || amountMinorUnits === undefined || !Number.isInteger(amountMinorUnits)) {
      return '—';
    }

    const iso = (currency ?? 'USD').trim().toUpperCase();
    const digits = CURRENCY_MINOR_UNIT_EXPONENTS[iso] ?? 2;
    const formattedMajor = this.minorUnitsToDecimalString(amountMinorUnits, digits);

    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: iso,
      minimumFractionDigits: digits,
      maximumFractionDigits: digits,
    }).format(Number(formattedMajor));
  }

  private minorUnitsToDecimalString(amountMinorUnits: number, fractionDigits: number): string {
    const isNegative = amountMinorUnits < 0;
    const absStr = Math.abs(amountMinorUnits).toString();

    if (fractionDigits === 0) {
      return isNegative ? `-${absStr}` : absStr;
    }

    const padded = absStr.padStart(fractionDigits + 1, '0');
    const whole = padded.slice(0, padded.length - fractionDigits);
    const fraction = padded.slice(padded.length - fractionDigits);
    return `${isNegative ? '-' : ''}${whole}.${fraction}`;
  }
}
