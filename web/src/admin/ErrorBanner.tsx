/** An error on an admin page: an alert, so a screen reader reads it out as it appears. */
export function ErrorBanner({ message }: { message: string }) {
  return (
    <div className="banner danger" role="alert">
      <p>{message}</p>
    </div>
  );
}
