CREATE TABLE `pairings` (
  `user_id` text PRIMARY KEY NOT NULL,
  `token` text NOT NULL,
  `expires_at` integer NOT NULL
);
