CREATE TABLE `task_attempts` (
	`seq` integer PRIMARY KEY AUTOINCREMENT NOT NULL,
	`message_id` text NOT NULL,
	`attempt_id` text NOT NULL,
	`status` text NOT NULL,
	`updated_at` integer NOT NULL,
	FOREIGN KEY (`message_id`) REFERENCES `messages`(`id`) ON UPDATE no action ON DELETE cascade
);
--> statement-breakpoint
CREATE UNIQUE INDEX `task_attempt` ON `task_attempts` (`message_id`,`attempt_id`);--> statement-breakpoint
CREATE INDEX `task_latest` ON `task_attempts` (`message_id`,`seq`);