import { useId } from 'react';

export function ViewSwitch<T extends string>({ label, value, options, onChange }: {
  label: string; value: T; options: readonly { value: T; label: string }[]; onChange: (value: T) => void;
}) {
  const name = useId();
  return <fieldset className="view-switch">
    <legend>{label}</legend>
    <div>{options.map(option => <label key={option.value} className={option.value === value ? 'selected' : ''}>
      <input type="radio" name={name} value={option.value} checked={option.value === value}
        onChange={() => onChange(option.value)} />
      <span>{option.label}</span>
    </label>)}</div>
  </fieldset>;
}
