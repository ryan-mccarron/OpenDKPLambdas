-- OpenDKP schema for MySQL 8.4 LTS (also valid on 8.0).
-- Creates a new, empty database. To bring an existing OpenDKP database up to date, use upgrade-to-mysql84.sql instead.
--
-- Changes from the original 2019 dump (MySQL 5.6):
--   * utf8mb4 / utf8mb4_0900_ai_ci everywhere instead of latin1
--   * characters.main_change added (used by the API but missing from the old dump)
--   * character names unique per guild (clientId, name) instead of across all guilds
--   * admin setting names unique per guild (primary key) instead of across all guilds
--   * no integer display widths or AUTO_INCREMENT seeds (deprecated / dump artefacts)
--
-- Usage:
--   CREATE DATABASE opendkp CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
--   mysql -h <host> -u <user> -p opendkp < opendkp-db-structure.sql

SET NAMES utf8mb4 COLLATE utf8mb4_0900_ai_ci;
SET @OLD_FOREIGN_KEY_CHECKS = @@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS = 0;

DROP TABLE IF EXISTS `user_x_character`;
DROP TABLE IF EXISTS `user_requests`;
DROP TABLE IF EXISTS `ticks_x_characters`;
DROP TABLE IF EXISTS `ticks`;
DROP TABLE IF EXISTS `items_x_characters`;
DROP TABLE IF EXISTS `raids`;
DROP TABLE IF EXISTS `pools`;
DROP TABLE IF EXISTS `items`;
DROP TABLE IF EXISTS `adjustments`;
DROP TABLE IF EXISTS `characters`;
DROP TABLE IF EXISTS `cache`;
DROP TABLE IF EXISTS `audit`;
DROP TABLE IF EXISTS `admin_settings`;
DROP TABLE IF EXISTS `clients`;

CREATE TABLE `clients` (
  `clientId` varchar(256) NOT NULL,
  `name` varchar(256) NOT NULL,
  `subdomain` varchar(256) NOT NULL,
  `identity` varchar(256) NOT NULL,
  `userPool` varchar(256) NOT NULL,
  `webClientId` varchar(256) NOT NULL,
  `assumedRole` varchar(256) DEFAULT NULL,
  `website` varchar(256) DEFAULT NULL,
  `forums` varchar(256) DEFAULT NULL,
  PRIMARY KEY (`clientId`),
  UNIQUE KEY `clientId_UNIQUE` (`clientId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='one row per guild (tenant)';

CREATE TABLE `admin_settings` (
  `clientId` varchar(255) NOT NULL,
  `setting_name` varchar(45) NOT NULL,
  `setting_value` longtext NOT NULL,
  `updated_by` varchar(45) NOT NULL,
  `updated_timestamp` datetime NOT NULL,
  PRIMARY KEY (`setting_name`,`clientId`),
  KEY `fkey_admin_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_admin_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='table holds data related to admin settings';

CREATE TABLE `audit` (
  `clientId` varchar(255) NOT NULL,
  `id` int NOT NULL AUTO_INCREMENT,
  `CognitoUser` varchar(45) NOT NULL,
  `Timestamp` datetime NOT NULL,
  `Action` varchar(45) NOT NULL,
  `OldValue` longtext,
  `NewValue` longtext,
  PRIMARY KEY (`id`,`clientId`),
  UNIQUE KEY `id_UNIQUE` (`id`),
  KEY `fkey_audit_clientid_idx` (`clientId`),
  CONSTRAINT `fkey_audit_clientid` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to track changes for audit review';

CREATE TABLE `cache` (
  `id` int NOT NULL AUTO_INCREMENT,
  `clientId` varchar(255) NOT NULL,
  `cache_name` varchar(45) NOT NULL,
  `cache_value` longtext NOT NULL,
  `cache_expires` datetime NOT NULL,
  `cache_updated` datetime NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `id_UNIQUE` (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE `characters` (
  `clientId` varchar(256) NOT NULL,
  `id_character` int NOT NULL AUTO_INCREMENT,
  `id_associated` int NOT NULL DEFAULT '-1',
  `active` tinyint NOT NULL DEFAULT '1',
  `name` varchar(45) NOT NULL,
  `rank` varchar(45) DEFAULT NULL,
  `class` varchar(45) DEFAULT NULL,
  `level` int DEFAULT NULL,
  `race` varchar(45) DEFAULT NULL,
  `gender` varchar(45) DEFAULT NULL,
  `guild` varchar(45) DEFAULT NULL,
  `main_change` datetime DEFAULT NULL,
  PRIMARY KEY (`id_character`,`clientId`),
  UNIQUE KEY `id_UNIQUE` (`id_character`),
  UNIQUE KEY `client_name_UNIQUE` (`clientId`,`name`),
  KEY `fkey_clientid_idx` (`clientId`),
  CONSTRAINT `fkey_clientid` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table used to store character data';

CREATE TABLE `adjustments` (
  `clientId` varchar(255) NOT NULL,
  `id_adjustment` int NOT NULL AUTO_INCREMENT,
  `id_character` int NOT NULL,
  `name` varchar(45) NOT NULL,
  `description` varchar(45) DEFAULT NULL,
  `value` double NOT NULL DEFAULT '0',
  `timestamp` datetime NOT NULL,
  PRIMARY KEY (`id_adjustment`,`clientId`),
  UNIQUE KEY `id_adjustment_UNIQUE` (`id_adjustment`),
  KEY `fk_adjust_char_id_idx` (`id_character`),
  KEY `fkey_adjust_clientid_idx` (`clientId`),
  CONSTRAINT `fkey_adjust_char_id` FOREIGN KEY (`id_character`) REFERENCES `characters` (`id_character`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_adjust_clientid` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to store manual dkp adjustments';

CREATE TABLE `items` (
  `id_item` int NOT NULL AUTO_INCREMENT,
  `name` varchar(45) NOT NULL,
  `lucylink` varchar(45) DEFAULT NULL,
  PRIMARY KEY (`id_item`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to track dkp items';

CREATE TABLE `pools` (
  `id_pool` int NOT NULL AUTO_INCREMENT,
  `name` varchar(45) NOT NULL,
  `description` varchar(45) DEFAULT NULL,
  `order` int NOT NULL DEFAULT '99',
  PRIMARY KEY (`id_pool`),
  UNIQUE KEY `id_UNIQUE` (`id_pool`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to define individual dkp pools';

CREATE TABLE `raids` (
  `clientId` varchar(255) NOT NULL,
  `id_raid` int NOT NULL AUTO_INCREMENT,
  `id_pool` int NOT NULL,
  `name` varchar(45) NOT NULL,
  `timestamp` datetime NOT NULL,
  `updated_by` varchar(45) DEFAULT 'system',
  `updated_timestamp` datetime DEFAULT NULL,
  PRIMARY KEY (`id_raid`,`clientId`),
  UNIQUE KEY `id_raid_UNIQUE` (`id_raid`),
  KEY `fkey_raids_pool_id_idx` (`id_pool`),
  KEY `fkey_raids_clientid_idx` (`clientId`),
  CONSTRAINT `fkey_raids_clientid` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_raids_pool_id` FOREIGN KEY (`id_pool`) REFERENCES `pools` (`id_pool`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to store dkp raids';

CREATE TABLE `items_x_characters` (
  `transaction_id` int NOT NULL AUTO_INCREMENT,
  `clientId` varchar(255) NOT NULL,
  `character_id` int NOT NULL,
  `item_id` int NOT NULL,
  `raid_id` int NOT NULL DEFAULT '-1',
  `dkp` double NOT NULL DEFAULT '0',
  PRIMARY KEY (`transaction_id`,`clientId`,`character_id`,`item_id`,`raid_id`),
  UNIQUE KEY `transaction_id_UNIQUE` (`transaction_id`),
  KEY `fkey_items_character_idx` (`character_id`),
  KEY `fkey_items_item_idx` (`item_id`),
  KEY `fkey_items_raid_id_idx` (`raid_id`),
  KEY `fkey_items_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_items_character` FOREIGN KEY (`character_id`) REFERENCES `characters` (`id_character`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_items_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_items_item` FOREIGN KEY (`item_id`) REFERENCES `items` (`id_item`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_items_raid_id` FOREIGN KEY (`raid_id`) REFERENCES `raids` (`id_raid`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to map character and items';

CREATE TABLE `ticks` (
  `clientId` varchar(255) NOT NULL,
  `tick_id` int NOT NULL AUTO_INCREMENT,
  `raid_id` int NOT NULL,
  `value` double NOT NULL DEFAULT '0',
  `description` varchar(45) DEFAULT NULL,
  PRIMARY KEY (`tick_id`,`clientId`),
  UNIQUE KEY `tick_id_UNIQUE` (`tick_id`),
  KEY `fkey_entries_raids_id_idx` (`raid_id`),
  KEY `fkey_entries_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_entries_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_entries_raids_id` FOREIGN KEY (`raid_id`) REFERENCES `raids` (`id_raid`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to correlate characters to raids';

CREATE TABLE `ticks_x_characters` (
  `clientId` varchar(255) NOT NULL,
  `id` int NOT NULL AUTO_INCREMENT,
  `id_character` int NOT NULL,
  `id_tick` int NOT NULL,
  PRIMARY KEY (`id`,`clientId`),
  UNIQUE KEY `id_UNIQUE` (`id`),
  KEY `fkey_tick_charId_idx` (`id_character`),
  KEY `fkey_tick_tickId_idx` (`id_tick`),
  KEY `fkey_tick_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_tick_charId` FOREIGN KEY (`id_character`) REFERENCES `characters` (`id_character`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_tick_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `fkey_tick_tickId` FOREIGN KEY (`id_tick`) REFERENCES `ticks` (`tick_id`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to connect ticks to characters';

CREATE TABLE `user_requests` (
  `clientId` varchar(255) NOT NULL,
  `id` int NOT NULL AUTO_INCREMENT,
  `requestor` varchar(45) NOT NULL,
  `request_type` int NOT NULL,
  `request_status` int NOT NULL,
  `request_details` longtext NOT NULL,
  `request_timestamp` datetime NOT NULL,
  `request_approver` varchar(45) NOT NULL,
  `reviewed_timestamp` datetime NOT NULL,
  PRIMARY KEY (`id`,`clientId`),
  UNIQUE KEY `id_UNIQUE` (`id`),
  KEY `fkey_userrequests_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_userrequests_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to hold pending requests from users to admins';

CREATE TABLE `user_x_character` (
  `clientId` varchar(255) NOT NULL,
  `user` varchar(45) NOT NULL,
  `id_character` int NOT NULL,
  `approved_by` varchar(45) NOT NULL,
  PRIMARY KEY (`user`,`id_character`,`clientId`),
  KEY `userCharFkey_idx` (`id_character`),
  KEY `fkey_clientId_idx` (`clientId`),
  CONSTRAINT `fkey_userxchar_clientId` FOREIGN KEY (`clientId`) REFERENCES `clients` (`clientId`) ON DELETE CASCADE ON UPDATE CASCADE,
  CONSTRAINT `userCharFkey` FOREIGN KEY (`id_character`) REFERENCES `characters` (`id_character`) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='a table to relate users to their characters';

SET FOREIGN_KEY_CHECKS = @OLD_FOREIGN_KEY_CHECKS;
