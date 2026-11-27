#pragma once
#include <stdbool.h>
#include <stdarg.h>

bool relay_should_stop(void);
void relay_ready(void);
void relay_remember_error(const char *format, va_list args);
void relay_report_exit(int code);
