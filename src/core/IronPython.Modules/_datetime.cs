// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

using IronPython.Runtime;
using IronPython.Runtime.Operations;
using IronPython.Runtime.Types;

using Microsoft.Scripting;
using Microsoft.Scripting.Runtime;

[assembly: PythonModule("_datetime", typeof(IronPython.Modules.PythonDateTime))]
namespace IronPython.Modules {
    public class PythonDateTime {
        public static readonly int MAXYEAR = DateTime.MaxValue.Year;
        public static readonly int MINYEAR = DateTime.MinValue.Year;
        public const string __doc__ = "Provides functions and types for working with dates and times.";

        [PythonType]
        public class timedelta : ICodeFormattable {
            internal int _days;
            internal int _seconds;
            internal int _microseconds;

            private TimeSpan _tsWithDaysAndSeconds, _tsWithSeconds; // value type
            private bool _fWithDaysAndSeconds = false; // whether _tsWithDaysAndSeconds initialized
            private bool _fWithSeconds = false;

            internal static readonly timedelta Zero = new timedelta(0, 0, 0);
            internal static readonly timedelta _DayResolution = new timedelta(1, 0, 0);
            // class attributes:
            public static readonly timedelta resolution = new timedelta(0, 0, 1);
            public static readonly timedelta min = new timedelta(-MAXDAYS, 0, 0);
            public static readonly timedelta max = new timedelta(MAXDAYS, 86399, 999999);

            private const int MAXDAYS = 999999999;
            private const double SECONDSPERDAY = 24 * 60 * 60;

            internal timedelta(double days, double seconds, double microsecond)
                : this(days, seconds, microsecond, 0, 0, 0, 0) {
            }

            internal timedelta(TimeSpan ts, double microsecond)
                : this(ts.Days, ts.Seconds, microsecond, ts.Milliseconds, ts.Minutes, ts.Hours, 0) {
            }

            public timedelta(double days, double seconds, double microseconds, double milliseconds, double minutes, double hours, double weeks) {
                double totalSeconds = (((weeks * 7 + days) * 24 + hours) * 60 + minutes) * 60 + seconds;
                CheckDouble(totalSeconds);

                double totalSecondsSharp = Math.Floor(totalSeconds);
                double totalSecondsFloat = totalSeconds - totalSecondsSharp;

                double totalMicroseconds = Math.Round(totalSecondsFloat * 1e6 + milliseconds * 1000 + microseconds);
                CheckDouble(totalMicroseconds);

                double otherSecondsFromMicroseconds = Math.Floor(totalMicroseconds / 1e6);

                totalSecondsSharp += otherSecondsFromMicroseconds;
                totalMicroseconds -= otherSecondsFromMicroseconds * 1e6;

                if (totalSecondsSharp > 0 && totalMicroseconds < 0) {
                    totalSecondsSharp -= 1;
                    totalMicroseconds += 1e6;
                }

                _days = ToInt(totalSecondsSharp / SECONDSPERDAY);
                _seconds = ToInt(totalSecondsSharp - _days * SECONDSPERDAY);

                if (_seconds < 0) {
                    _days--;
                    _seconds += (int)SECONDSPERDAY;
                }
                _microseconds = ToInt(totalMicroseconds);

                if (Math.Abs(_days) > MAXDAYS) {
                    throw PythonOps.OverflowError("days={0}; must have magnitude <= 999999999", _days);
                }

                static void CheckDouble(double d) {
                    if (double.IsInfinity(d)) {
                        throw PythonOps.OverflowError("cannot convert float infinity to integer");
                    } else if (double.IsNaN(d)) {
                        throw PythonOps.ValueError("cannot convert float NaN to integer");
                    }
                }

                static int ToInt(double d) {
                    if (Int32.MinValue <= d && d <= Int32.MaxValue) {
                        return (int)d;
                    } else {
                        CheckDouble(d);
                        return checked((int)d);
                    }
                }
            }

            public static timedelta __new__(CodeContext context, [NotNone] PythonType cls,
                double days = 0,
                double seconds = 0,
                double microseconds = 0,
                double milliseconds = 0,
                double minutes = 0,
                double hours = 0,
                double weeks = 0) {
                if (cls == DynamicHelpers.GetPythonTypeFromType(typeof(timedelta))) {
                    return new timedelta(days, seconds, microseconds, milliseconds, minutes, hours, weeks);
                } else {
                    var instance = cls.CreateInstance(context, days, seconds, microseconds, milliseconds, minutes, hours, weeks);
                    if (instance is not timedelta delta) throw PythonOps.TypeError("{0} is not a subclass of datetime.timedelta", cls);
                    return delta;
                }
            }

            // instance attributes:
            public int days {
                get { return _days; }
            }

            public int seconds {
                get { return _seconds; }
            }

            public int microseconds {
                get { return _microseconds; }
            }

            internal TimeSpan TimeSpanWithDaysAndSeconds {
                get {
                    if (!_fWithDaysAndSeconds) {
                        _tsWithDaysAndSeconds = new TimeSpan(_days, 0, 0, _seconds);
                        _fWithDaysAndSeconds = true;
                    }
                    return _tsWithDaysAndSeconds;
                }
            }

            internal TimeSpan TimeSpanWithSeconds {
                get {
                    if (!_fWithSeconds) {
                        _tsWithSeconds = TimeSpan.FromSeconds(_seconds);
                        _fWithSeconds = true;
                    }
                    return _tsWithSeconds;
                }
            }

            // supported operations:
            public static timedelta operator +([NotNone] timedelta self, [NotNone] timedelta other)
                => new timedelta(self._days + other._days, self._seconds + other._seconds, self._microseconds + other._microseconds);

            public static timedelta operator -([NotNone] timedelta self, [NotNone] timedelta other)
                => new timedelta(self._days - other._days, self._seconds - other._seconds, self._microseconds - other._microseconds);

            public static timedelta operator -([NotNone] timedelta self)
                => new timedelta(-self._days, -self._seconds, -self._microseconds);

            public static timedelta operator +([NotNone] timedelta self)
                => new timedelta(self._days, self._seconds, self._microseconds);

            public static timedelta operator *([NotNone] timedelta self, int other)
                => new timedelta(self._days * other, self._seconds * other, self._microseconds * other);

            public static timedelta operator *(int other, [NotNone] timedelta self) => self * other;

            public static timedelta operator *([NotNone] timedelta self, BigInteger other) => self * (int)other;

            public static timedelta operator *(BigInteger other, [NotNone] timedelta self) => (int)other * self;

            public static timedelta operator *([NotNone] timedelta self, double other) {
                DoubleOps.as_integer_ratio(other); // CPython calls this
                return new timedelta(self._days * other, self._seconds * other, self._microseconds * other);
            }

            public static timedelta operator *(double other, [NotNone] timedelta self) => self * other;

            public static timedelta operator /([NotNone] timedelta self, int other) {
                if (other == 0) throw PythonOps.ZeroDivisionError();
                return new timedelta((double)self._days / other, (double)self._seconds / other, (double)self._microseconds / other);
            }

            public static timedelta operator /([NotNone] timedelta self, BigInteger other) => self / (int)other;

            public static timedelta operator /([NotNone] timedelta self, double other) {
                if (other == 0) throw PythonOps.ZeroDivisionError();
                DoubleOps.as_integer_ratio(other); // CPython calls this
                return new timedelta(self._days / other, self._seconds / other, self._microseconds / other);
            }

            public static double operator /([NotNone] timedelta self, [NotNone] timedelta other)
                => DoubleOps.TrueDivide(self.total_seconds(), other.total_seconds());

            public timedelta __pos__() { return +this; }
            public timedelta __neg__() { return -this; }
            public timedelta __abs__() { return (_days > 0) ? this : -this; }

            [SpecialName]
            public timedelta FloorDivide(int y) => this / y;

            [SpecialName]
            public int FloorDivide([NotNone] timedelta y) => (int)DoubleOps.FloorDivide(total_seconds(), y.total_seconds());

            [SpecialName]
            public timedelta Mod([NotNone] timedelta y) => new timedelta(0, DoubleOps.Mod(total_seconds(), y.total_seconds()), 0);

            [SpecialName]
            public PythonTuple DivMod([NotNone] timedelta y) {
                var res = DoubleOps.DivMod(total_seconds(), y.total_seconds());
                return PythonTuple.MakeTuple(res[0], new timedelta(0, (double)res[1]!, 0));
            }

            public double total_seconds() {
                var total_microseconds = (double)this.microseconds + (this.seconds + this.days * 24.0 * 3600.0) * 1000000.0;
                return total_microseconds / 1000000.0;
            }

            public bool __bool__() {
                return this._days != 0 || this._seconds != 0 || this._microseconds != 0;
            }

            public PythonTuple __reduce__() {
                return PythonTuple.MakeTuple(
                    DynamicHelpers.GetPythonType(this),
                    PythonTuple.MakeTuple(_days, _seconds, _microseconds)
                );
            }

            public static object __getnewargs__(int days, int seconds, int microseconds) {
                return PythonTuple.MakeTuple(new timedelta(days, seconds, microseconds, 0, 0, 0, 0));
            }

            internal bool Equals(timedelta delta)
                => _days == delta._days && _seconds == delta._seconds && _microseconds == delta._microseconds;

            public override bool Equals(object? obj)
                => obj is timedelta delta && Equals(delta);

            public override int GetHashCode() {
                return this._days ^ this._seconds ^ this._microseconds;
            }

            public override string ToString() {
                StringBuilder sb = new StringBuilder();
                if (_days != 0) {
                    sb.Append(_days);
                    if (Math.Abs(_days) == 1)
                        sb.Append(" day, ");
                    else
                        sb.Append(" days, ");
                }

                var ts = TimeSpanWithSeconds;
                sb.AppendFormat("{0}:{1:d2}:{2:d2}", ts.Hours, ts.Minutes, ts.Seconds);

                if (_microseconds != 0)
                    sb.AppendFormat(".{0:d6}", _microseconds);

                return sb.ToString();
            }

            #region Rich Comparison Members

            private int CompareTo(timedelta delta) {
                int res = this._days - delta._days;
                if (res != 0) return res;

                res = this._seconds - delta._seconds;
                if (res != 0) return res;

                return this._microseconds - delta._microseconds;
            }

            public static bool operator >([NotNone] timedelta self, [NotNone] timedelta other) => self.CompareTo(other) > 0;

            public static bool operator <([NotNone] timedelta self, [NotNone] timedelta other) => self.CompareTo(other) < 0;

            public static bool operator >=([NotNone] timedelta self, [NotNone] timedelta other) => self.CompareTo(other) >= 0;

            public static bool operator <=([NotNone] timedelta self, [NotNone] timedelta other) => self.CompareTo(other) <= 0;

            #endregion

            #region ICodeFormattable Members

            public virtual string/*!*/ __repr__(CodeContext/*!*/ context) {
                if (_seconds == 0 && _microseconds == 0) {
                    return string.Format("datetime.timedelta({0})", _days);
                } else if (_microseconds == 0) {
                    return string.Format("datetime.timedelta({0}, {1})", _days, _seconds);
                } else {
                    return string.Format("datetime.timedelta({0}, {1}, {2})", _days, _seconds, _microseconds);
                }
            }

            #endregion
        }

        /// <summary>
        /// Appends the time in ISO format, with the terms selected by <paramref name="timespec"/>.
        /// </summary>
        internal static void FormatTime(StringBuilder sb, int hour, int minute, int second, int microsecond, string timespec) {
            switch (timespec) {
                case "auto":
                    if (microsecond != 0) goto case "microseconds";
                    goto case "seconds";
                case "hours":
                    sb.AppendFormat("{0:d2}", hour);
                    break;
                case "minutes":
                    sb.AppendFormat("{0:d2}:{1:d2}", hour, minute);
                    break;
                case "seconds":
                    sb.AppendFormat("{0:d2}:{1:d2}:{2:d2}", hour, minute, second);
                    break;
                case "milliseconds":
                    sb.AppendFormat("{0:d2}:{1:d2}:{2:d2}.{3:d3}", hour, minute, second, microsecond / 1000);
                    break;
                case "microseconds":
                    sb.AppendFormat("{0:d2}:{1:d2}:{2:d2}.{3:d6}", hour, minute, second, microsecond);
                    break;
                default:
                    throw PythonOps.ValueError("Unknown timespec value");
            }
        }

        internal static void ThrowIfInvalid(timedelta? delta, string funcname) {
            if (delta != null) {
                if (delta._microseconds != 0 || delta._seconds % 60 != 0) {
                    throw PythonOps.ValueError("tzinfo.{0}() must return a whole number of minutes", funcname);
                }

                int minutes = (int)(delta.TimeSpanWithDaysAndSeconds.TotalSeconds / 60);
                if (Math.Abs(minutes) >= 1440) {
                    throw PythonOps.ValueError("tzinfo.{0}() returned {1}; must be in -1439 .. 1439", funcname, minutes);
                }
            }
        }

        private static DateTime TimestampToUtcDateTime(object? timestamp) {
            double seconds = PythonTime.GetTimestamp(timestamp);
            if (PythonTime.TryTimestampToTicks(seconds, out long ticks)) {
                return new DateTime(ticks, DateTimeKind.Utc);
            }

            long year = (long)Math.Floor(seconds / 31556952) + 1970; // 31556952 is the average Gregorian year in seconds
            year = seconds < 0 ? Math.Min(year, 0) : Math.Max(year, 10000); // can land on 1 or 9999 near the limits
            throw PythonOps.ValueError("year {0} is out of range", year);
        }

        private static DateTime TimestampToLocalDateTime(object? timestamp)
            => PythonTime.UtcToLocalDateTime(TimestampToUtcDateTime(timestamp));

        internal enum InputKind { Year, Month, Day, Hour, Minute, Second, Microsecond }

        internal static void ValidateInput(InputKind kind, int value) {
            switch (kind) {
                case InputKind.Year:
                    if (value > DateTime.MaxValue.Year || value < DateTime.MinValue.Year) {
                        throw PythonOps.ValueError("year {0} is out of range", value);
                    }
                    break;
                case InputKind.Month:
                    if (value > 12 || value < 1) {
                        throw PythonOps.ValueError("month must be in 1..12");
                    }
                    break;
                case InputKind.Day:
                    // TODO: changing upper bound
                    if (value > 31 || value < 1) {
                        throw PythonOps.ValueError("day is out of range for month");
                    }
                    break;
                case InputKind.Hour:
                    if (value > 23 || value < 0) {
                        throw PythonOps.ValueError("hour must be in 0..23");
                    }
                    break;
                case InputKind.Minute:
                    if (value > 59 || value < 0) {
                        throw PythonOps.ValueError("minute must be in 0..59");
                    }
                    break;
                case InputKind.Second:
                    if (value > 59 || value < 0) {
                        throw PythonOps.ValueError("second must be in 0..59");
                    }
                    break;
                case InputKind.Microsecond:
                    if (value > 999999 || value < 0) {
                        throw PythonOps.ValueError("microsecond must be in 0..999999");
                    }
                    break;
            }
        }

        internal static bool IsNaiveTimeZone(tzinfo tz) {
            if (tz?.utcoffset(null) == null) return true;
            return false;
        }

        internal static int CastToInt(object o) {
            return PythonOps.Index(o) switch {
                int i => i,
                BigInteger bi => (int)bi,
                _ => throw new InvalidOperationException(),
            };
        }

        [PythonType]
        public class date : ICodeFormattable {
            internal DateTime _dateTime;
            // class attributes
            public static readonly date min = new date(new DateTime(1, 1, 1));
            public static readonly date max = new date(new DateTime(9999, 12, 31));
            public static readonly timedelta resolution = timedelta._DayResolution;

            // Make this parameterless constructor internal
            // so that the datetime module subclasses can use it,
            // if this was protected instead, then you couldn't
            // successfully call the public date constructor.
            // Due to overload resolution failing.
            // The protected version of this constructor matches
            // the public constructor due to KeywordArgReturnBuilder
            // related parameter processing,
            internal date() { }

            public date(int year, int month, int day) {
                PythonDateTime.ValidateInput(InputKind.Year, year);
                PythonDateTime.ValidateInput(InputKind.Month, month);
                PythonDateTime.ValidateInput(InputKind.Day, day);

                _dateTime = new DateTime(year, month, day);
            }

            internal date(DateTime value) {
                _dateTime = value.Date; // no hour, minute, second
            }

            // other constructors, all class methods
            public static object today() {
                return new date(DateTime.Today);
            }

            public static date fromordinal(int d) {
                if (d < 1) {
                    throw PythonOps.ValueError("ordinal must be >= 1");
                }
                return new date(min._dateTime.AddDays(d - 1));
            }

            public static date fromtimestamp(object? timestamp) {
                DateTime dt = TimestampToLocalDateTime(timestamp);
                return new date(dt.Year, dt.Month, dt.Day);
            }

            // instance attributes
            public int year {
                get { return _dateTime.Year; }
            }

            public int month {
                get { return _dateTime.Month; }
            }

            public int day {
                get { return _dateTime.Day; }
            }

            internal DateTime InternalDateTime {
                get { return _dateTime; }
                set { _dateTime = value; }
            }

            public static implicit operator DateTime([NotNone] date self) {
                return self._dateTime;
            }

            // supported operations
            public static date operator +([NotNone] date self, [NotNone] timedelta other) {
                try {
                    return new date(self._dateTime.AddDays(other.days));
                } catch {
                    throw PythonOps.OverflowError("date value out of range");
                }
            }
            public static date operator +([NotNone] timedelta other, [NotNone] date self) {
                try {
                    return new date(self._dateTime.AddDays(other.days));
                } catch {
                    throw PythonOps.OverflowError("date value out of range");
                }
            }

            public static date operator -([NotNone] date self, [NotNone] timedelta delta) {
                try {
                    return new date(self._dateTime.AddDays(-1 * delta.days));
                } catch {
                    throw PythonOps.OverflowError("date value out of range");
                }
            }

            public static timedelta operator -([NotNone] date self, [NotNone] date other) {
                TimeSpan ts = self._dateTime - other._dateTime;
                return new timedelta(0, ts.TotalSeconds, ts.Milliseconds * 1000);
            }

            public virtual PythonTuple __reduce__() {
                return PythonTuple.MakeTuple(DynamicHelpers.GetPythonType(this), PythonTuple.MakeTuple(_dateTime.Year, _dateTime.Month, _dateTime.Day));
            }

            public static object __getnewargs__(CodeContext context, int year, int month, int day) {
                return PythonTuple.MakeTuple(new date(year, month, day));
            }

            public object replace() {
                return this;
            }

            // instance methods
            public virtual date replace(CodeContext/*!*/ context, [ParamDictionary] IDictionary<object, object> dict) {
                int year2 = _dateTime.Year;
                int month2 = _dateTime.Month;
                int day2 = _dateTime.Day;

                foreach (KeyValuePair<object, object> kvp in (IDictionary<object, object>)dict) {
                    if (kvp.Key is not string strVal) continue;

                    switch (strVal) {
                        case "year": year2 = CastToInt(kvp.Value); break;
                        case "month": month2 = CastToInt(kvp.Value); break;
                        case "day": day2 = CastToInt(kvp.Value); break;
                        default: throw PythonOps.TypeError("{0} is an invalid keyword argument for this function", kvp.Key);
                    }
                }

                return new date(year2, month2, day2);
            }

            public virtual object timetuple() {
                return PythonTime.GetDateTimeTuple(_dateTime);
            }

            public int toordinal() {
                return (_dateTime - min._dateTime).Days + 1;
            }

            public int weekday() { return PythonTime.Weekday(_dateTime); }

            public int isoweekday() { return PythonTime.IsoWeekday(_dateTime); }

            private DateTime FirstDayOfIsoYear(int year) {
                DateTime firstDay = new DateTime(year, 1, 1);
                DateTime firstIsoDay = firstDay;

                switch (firstDay.DayOfWeek) {
                    case DayOfWeek.Sunday:
                        firstIsoDay = firstDay.AddDays(1);
                        break;
                    case DayOfWeek.Monday:
                    case DayOfWeek.Tuesday:
                    case DayOfWeek.Wednesday:
                    case DayOfWeek.Thursday:
                        firstIsoDay = firstDay.AddDays(-1 * ((int)firstDay.DayOfWeek - 1));
                        break;
                    case DayOfWeek.Friday:
                        firstIsoDay = firstDay.AddDays(3);
                        break;
                    case DayOfWeek.Saturday:
                        firstIsoDay = firstDay.AddDays(2);
                        break;
                }
                return firstIsoDay;
            }

            public PythonTuple isocalendar() {
                DateTime firstDayOfLastIsoYear = FirstDayOfIsoYear(_dateTime.Year - 1);
                DateTime firstDayOfThisIsoYear = FirstDayOfIsoYear(_dateTime.Year);
                DateTime firstDayOfNextIsoYear = FirstDayOfIsoYear(_dateTime.Year + 1);

                int year, days;
                if (firstDayOfThisIsoYear <= _dateTime && _dateTime < firstDayOfNextIsoYear) {
                    year = _dateTime.Year;
                    days = (_dateTime - firstDayOfThisIsoYear).Days;
                } else if (_dateTime < firstDayOfThisIsoYear) {
                    year = _dateTime.Year - 1;
                    days = (_dateTime - firstDayOfLastIsoYear).Days;
                } else {
                    year = _dateTime.Year + 1;
                    days = (_dateTime - firstDayOfNextIsoYear).Days;
                }

                return PythonTuple.MakeTuple(year, days / 7 + 1, days % 7 + 1);
            }

            public string isoformat() {
                return _dateTime.ToString("yyyy-MM-dd");
            }

            public override string ToString() {
                return isoformat();
            }

            public string ctime() {
                return _dateTime.ToString("ddd MMM ", CultureInfo.InvariantCulture) +
                    string.Format(CultureInfo.InvariantCulture, "{0,2}", _dateTime.Day) +
                    _dateTime.ToString(" HH:mm:ss yyyy", CultureInfo.InvariantCulture);
            }

            public virtual string strftime(CodeContext/*!*/ context, [NotNone] string dateFormat) {
                return PythonTime.strftime(context, dateFormat, _dateTime, null);
            }

            public override bool Equals(object? obj) {
                return obj is date other && this._dateTime == other._dateTime;
            }

            public override int GetHashCode() {
                return _dateTime.GetHashCode();
            }

            #region Rich Comparison Members

            internal virtual int CompareTo(date other) => this._dateTime.CompareTo(other._dateTime);

            public static bool operator >([NotNone] date self, [NotNone] date other) => self.CompareTo(other) > 0;

            public static bool operator <([NotNone] date self, [NotNone] date other) => self.CompareTo(other) < 0;

            public static bool operator >=([NotNone] date self, [NotNone] date other) => self.CompareTo(other) >= 0;

            public static bool operator <=([NotNone] date self, [NotNone] date other) => self.CompareTo(other) <= 0;

            #endregion

            #region ICodeFormattable Members

            public virtual string/*!*/ __repr__(CodeContext/*!*/ context) {
                return string.Format("datetime.date({0}, {1}, {2})", _dateTime.Year, _dateTime.Month, _dateTime.Day);
            }

            public virtual string __format__(CodeContext/*!*/ context, [NotNone] string dateFormat) {
                if (string.IsNullOrEmpty(dateFormat)) {
                    return PythonOps.ToString(context, this);
                } else {
                    return strftime(context, dateFormat);
                }
            }

            // overload to make test_datetime happy
            public string __format__(CodeContext/*!*/ context, [NotNone] object spec) {
                if (spec is string s) return __format__(context, s);
                if (spec is Extensible<string> es) return __format__(context, es.Value);
                throw PythonOps.TypeError("__format__() argument 1 must be str, not {0}", PythonOps.GetPythonTypeName(spec));
            }

            #endregion
        }

        [PythonType]
        public class datetime : date, ICodeFormattable {
            internal int _lostMicroseconds;
            internal tzinfo? _tz;

            // class attributes
            public static new readonly datetime max = new datetime(DateTime.MaxValue, 999, null);
            public static new readonly datetime min = new datetime(DateTime.MinValue, 0, null);
            public static new readonly timedelta resolution = timedelta.resolution;

            private UnifiedDateTime? _utcDateTime;

            private const long TicksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;

            public datetime(int year,
                int month,
                int day,
                int hour = 0,
                int minute = 0,
                int second = 0,
                int microsecond = 0,
                tzinfo? tzinfo = null) {

                PythonDateTime.ValidateInput(InputKind.Year, year);
                PythonDateTime.ValidateInput(InputKind.Month, month);
                PythonDateTime.ValidateInput(InputKind.Day, day);
                PythonDateTime.ValidateInput(InputKind.Hour, hour);
                PythonDateTime.ValidateInput(InputKind.Minute, minute);
                PythonDateTime.ValidateInput(InputKind.Second, second);
                PythonDateTime.ValidateInput(InputKind.Microsecond, microsecond);

                InternalDateTime = new DateTime(year, month, day, hour, minute, second, microsecond / 1000);
                _lostMicroseconds = microsecond % 1000;
                _tz = tzinfo;
            }

            public datetime([NotNone] Bytes bytes) {
                var byteArray = bytes.UnsafeByteArray;
                if (byteArray.Length != 10) {
                    throw PythonOps.TypeError("an integer is required");
                }

                int microSeconds = (((int)byteArray[7]) << 16) | ((int)byteArray[8] << 8) | (int)byteArray[9];
                int month = (int)byteArray[2];
                if (month == 0 || month > 12) {
                    throw PythonOps.TypeError("invalid month");
                }
                InternalDateTime = new DateTime(
                    (((int)byteArray[0]) << 8) | (int)byteArray[1],
                    month,
                    (int)byteArray[3],
                    (int)byteArray[4],
                    (int)byteArray[5],
                    (int)byteArray[6],
                    microSeconds / 1000
                );
                _lostMicroseconds = microsecond % 1000;
            }

            public datetime([NotNone] Bytes bytes, [NotNone] tzinfo tzinfo)
                : this(bytes) {
                _tz = tzinfo;
            }

            public datetime(DateTime dt)
                : this(dt, null) {
            }

            public datetime(DateTime dt, tzinfo? tzinfo)
                : this(dt, (int)((dt.Ticks / TicksPerMicrosecond) % 1000), tzinfo) {
            }

            // just present to match CPython's error messages...
            public datetime([NotNone] params object[] args) {
                if (args.Length < 3) {
                    throw PythonOps.TypeError("function takes at least 3 arguments ({0} given)", args.Length);
                } else if (args.Length > 8) {
                    throw PythonOps.TypeError("function takes at most 8 arguments ({0} given)", args.Length);
                }

                for (int i = 0; i < args.Length && i < 7; i++) { // 8 is the offset of tzinfo
                    if (args[i] is not int) {
                        throw PythonOps.TypeError("an integer is required");
                    }
                }

                if (args.Length > 7 && !(args[7] is tzinfo || args[7] == null)) {
                    throw PythonOps.TypeError("tzinfo argument must be None or of a tzinfo subclass, not type '{0}'", PythonOps.GetPythonTypeName(args[7]));
                }

                // the above cases should cover all binding failures...
                throw new InvalidOperationException();
            }

            internal datetime(DateTime dt, int lostMicroseconds, tzinfo? tzinfo) {
                this.InternalDateTime = new DateTime(dt.Year, dt.Month, dt.Day, dt.Hour, dt.Minute, dt.Second);
                this._lostMicroseconds = dt.Millisecond * 1000 + lostMicroseconds;
                this._tz = tzinfo;

                // make sure both are positive, and lostMicroseconds < 1000
                if (_lostMicroseconds < 0) {
                    try {
                        InternalDateTime = InternalDateTime.AddMilliseconds(_lostMicroseconds / 1000 - 1);
                    } catch {
                        throw PythonOps.OverflowError("date value out of range");
                    }
                    _lostMicroseconds = _lostMicroseconds % 1000 + 1000;
                }

                if (_lostMicroseconds > 999) {
                    try {
                        InternalDateTime = InternalDateTime.AddMilliseconds(_lostMicroseconds / 1000);
                    } catch {
                        throw PythonOps.OverflowError("date value out of range");
                    }
                    _lostMicroseconds = _lostMicroseconds % 1000;
                }
            }

            // other constructors, all class methods:
            public static object now(tzinfo? tz = null) {
                if (tz != null) {
                    return tz.fromutc(new datetime(DateTime.UtcNow, 0, tz));
                } else {
                    return new datetime(DateTime.Now, 0, null);
                }
            }

            public static object utcnow() {
                return new datetime(DateTime.UtcNow, 0, null);
            }

            public static new object today() {
                return new datetime(DateTime.Now, 0, null);
            }

            public static object fromtimestamp(object? timestamp, tzinfo? tz = null) {
                if (tz != null) {
                    return tz.fromutc(new datetime(TimestampToUtcDateTime(timestamp), tz));
                } else {
                    return new datetime(TimestampToLocalDateTime(timestamp));
                }
            }

            public static datetime utcfromtimestamp(object? timestamp) {
                return new datetime(TimestampToUtcDateTime(timestamp), null);
            }

            public static new datetime fromordinal(int d) {
                if (d < 1) {
                    throw PythonOps.ValueError("ordinal must be >= 1");
                }
                return new datetime(DateTime.MinValue + new TimeSpan(d - 1, 0, 0, 0), 0, null);
            }

            public static object combine([NotNone] date date, [NotNone] time time) {
                return new datetime(date.year, date.month, date.day, time.hour, time.minute, time.second, time.microsecond, time.tzinfo);
            }

            // instance attributes
            public int hour {
                get { return InternalDateTime.Hour; }
            }

            public int minute {
                get { return InternalDateTime.Minute; }
            }

            public int second {
                get { return InternalDateTime.Second; }
            }

            public int microsecond {
                get { return InternalDateTime.Millisecond * 1000 + _lostMicroseconds; }
            }

            public object? tzinfo {
                get { return _tz; }
            }

            private UnifiedDateTime UtcDateTime {
                get {
                    if (_utcDateTime == null) {
                        _utcDateTime = new UnifiedDateTime {
                            DateTime = InternalDateTime,
                            LostMicroseconds = _lostMicroseconds
                        };

                        timedelta? delta = this.utcoffset();
                        if (delta != null) {
                            datetime utced = this - delta;
                            _utcDateTime.DateTime = utced.InternalDateTime;
                            _utcDateTime.LostMicroseconds = utced._lostMicroseconds;
                        }
                    }
                    return _utcDateTime;
                }
            }

            // supported operations
            public static datetime operator +([NotNone] datetime date, [NotNone] timedelta delta) {
                try {
                    return new datetime(date.InternalDateTime.Add(delta.TimeSpanWithDaysAndSeconds), delta._microseconds + date._lostMicroseconds, date._tz);
                } catch (ArgumentException) {
                    throw new OverflowException("date value out of range");
                }
            }

            public static datetime operator +([NotNone] timedelta delta, [NotNone] datetime date) {
                try {
                    return new datetime(date.InternalDateTime.Add(delta.TimeSpanWithDaysAndSeconds), delta._microseconds + date._lostMicroseconds, date._tz);
                } catch (ArgumentException) {
                    throw new OverflowException("date value out of range");
                }
            }

            public static datetime operator -([NotNone] datetime date, [NotNone] timedelta delta) {
                DateTime dt;
                try {
                    dt = date.InternalDateTime.Subtract(delta.TimeSpanWithDaysAndSeconds);
                } catch (ArgumentException e) {
                    throw new OverflowException(e.Message);
                }

                return new datetime(dt, date._lostMicroseconds - delta._microseconds, date._tz);
            }

            public static timedelta operator -([NotNone] datetime date, [NotNone] datetime other) {
                if (CheckTzInfoBeforeCompare(date, other)) {
                    return new timedelta(date.InternalDateTime - other.InternalDateTime, date._lostMicroseconds - other._lostMicroseconds);
                } else {
                    return new timedelta(date.UtcDateTime.DateTime - other.UtcDateTime.DateTime, date.UtcDateTime.LostMicroseconds - other.UtcDateTime.LostMicroseconds);
                }
            }

            // instance methods
            public date date() {
                return new date(year, month, day);
            }

            [Documentation("gets the datetime w/o the time zone component")]
            public time time() {
                return new time(hour, minute, second, microsecond, null);
            }

            public object timetz() {
                return new time(hour, minute, second, microsecond, _tz);
            }

            [Documentation("gets a new datetime object with the fields provided as keyword arguments replaced.")]
            public override date replace(CodeContext/*!*/ context, [ParamDictionary] IDictionary<object, object> dict) {
                int lyear = year;
                int lmonth = month;
                int lday = day;
                int lhour = hour;
                int lminute = minute;
                int lsecond = second;
                int lmicrosecond = microsecond;
                tzinfo? tz = _tz;

                foreach (KeyValuePair<object, object> kvp in (IDictionary<object, object>)dict) {
                    if (kvp.Key is not string key) continue;

                    switch (key) {
                        case "year":
                            lyear = CastToInt(kvp.Value);
                            break;
                        case "month":
                            lmonth = CastToInt(kvp.Value);
                            break;
                        case "day":
                            lday = CastToInt(kvp.Value);
                            break;
                        case "hour":
                            lhour = CastToInt(kvp.Value);
                            break;
                        case "minute":
                            lminute = CastToInt(kvp.Value);
                            break;
                        case "second":
                            lsecond = CastToInt(kvp.Value);
                            break;
                        case "microsecond":
                            lmicrosecond = CastToInt(kvp.Value);
                            break;
                        case "tzinfo":
                            tz = kvp.Value as tzinfo;
                            break;
                        default:
                            throw PythonOps.TypeError("{0} is an invalid keyword argument for this function", kvp.Key);
                    }
                }
                return new datetime(lyear, lmonth, lday, lhour, lminute, lsecond, lmicrosecond, tz);
            }

            public object astimezone(tzinfo? tz = null) {
                if (_tz != null && tz == _tz)
                    return this;

#if PYTHON_36_OR_GREATER
                // naive datetime assumes local time
                var offset = utcoffset() ?? new timedelta(TimeZoneInfo.Local.GetUtcOffset(InternalDateTime), 0);
#else
                var offset = utcoffset() ?? throw PythonOps.ValueError("astimezone() requires an aware datetime");
#endif
                datetime utc = this - offset;

                // no tz means the local timezone (https://github.com/IronLanguages/ironpython3/issues/1136)
                tz ??= timezone.GetTimezone(DateTime.SpecifyKind(utc.InternalDateTime, DateTimeKind.Utc), TimeZoneInfo.Local);

                utc._tz = tz;
                return tz.fromutc(utc);
            }

            public timedelta? utcoffset() {
                if (_tz == null) return null;
                timedelta? delta = _tz.utcoffset(this);
                PythonDateTime.ThrowIfInvalid(delta, "utcoffset");
                return delta;
            }

            public timedelta? dst() {
                if (_tz == null) return null;
                timedelta? delta = _tz.dst(this);
                PythonDateTime.ThrowIfInvalid(delta, "dst");
                return delta;
            }

            public object? tzname() {
                if (_tz == null) return null;
                return _tz.tzname(this);
            }

            public override object timetuple() {
                return PythonTime.GetDateTimeTuple(InternalDateTime, null, _tz);
            }

            public object utctimetuple() {
                if (_tz == null)
                    return PythonTime.GetDateTimeTuple(InternalDateTime, false);
                else {
                    var dt = this;
                    var offset = utcoffset();
                    if (offset is not null) dt -= offset;
                    return PythonTime.GetDateTimeTuple(dt.InternalDateTime, false);
                }
            }

            public string isoformat(char sep = 'T', [NotNone] string timespec = "auto") {
                StringBuilder sb = new StringBuilder();
                sb.AppendFormat("{0:d4}-{1:d2}-{2:d2}{3}", year, month, day, sep);
                PythonDateTime.FormatTime(sb, hour, minute, second, microsecond, timespec);

                timedelta? delta = utcoffset();
                if (delta != null) {
                    var ts = delta.TimeSpanWithDaysAndSeconds;
                    if (ts >= TimeSpan.Zero) {
                        sb.AppendFormat("+{0:d2}:{1:d2}", ts.Hours, ts.Minutes);
                    } else {
                        sb.AppendFormat("-{0:d2}:{1:d2}", -ts.Hours, -ts.Minutes);
                    }
                }

                return sb.ToString();
            }

            internal static bool CheckTzInfoBeforeCompare(datetime self, datetime other) {
                if (self._tz == other._tz) {
                    return true; // has the same TzInfo, Utcoffset will be skipped
                } else {
                    if ((self.utcoffset() is null) != (other.utcoffset() is null))
                        throw PythonOps.TypeError("can't compare offset-naive and offset-aware datetimes");

                    return false;
                }
            }

            public override bool Equals(object? obj) {
                if (obj is not datetime other) return false;

                if (_tz == other._tz) {
                    return this.InternalDateTime.Equals(other.InternalDateTime) && this._lostMicroseconds == other._lostMicroseconds;
                } else {
                    if ((utcoffset() is null) != (other.utcoffset() is null)) return false; // mixed tz-aware & naive

                    // hack
                    TimeSpan delta = this.InternalDateTime - other.InternalDateTime;
                    if (Math.Abs(delta.TotalHours) > 24 * 2) {
                        return false;
                    } else {
                        return this.UtcDateTime.Equals(other.UtcDateTime);
                    }
                }
            }

            public override int GetHashCode() {
                return this.UtcDateTime.DateTime.GetHashCode() ^ this.UtcDateTime.LostMicroseconds;
            }

            public override string ToString() {
                return isoformat(' ');
            }

            public override PythonTuple __reduce__() {
                return PythonTuple.MakeTuple(
                    DynamicHelpers.GetPythonType(this),
                    PythonTuple.MakeTuple(
                        InternalDateTime.Year,
                        InternalDateTime.Month,
                        InternalDateTime.Day,
                        InternalDateTime.Hour,
                        InternalDateTime.Minute,
                        InternalDateTime.Second,
                        this.microsecond,
                        this.tzinfo
                    )
                );
            }

            public override string strftime(CodeContext/*!*/ context, [NotNone] string dateFormat) {
                return PythonTime.strftime(context, dateFormat, _dateTime, microsecond, _tz?.GetTimeZoneInfo(this));
            }

            public double timestamp() {
                if (tzinfo is null) {
                    // _dateTime only holds milliseconds, add back the remaining microseconds
                    return PythonTime.TicksToTimestamp(_dateTime.AddTicks(_lostMicroseconds * 10).ToUniversalTime().Ticks);
                } else {
                    return (this - new datetime(new DateTime(1970, 1, 1), timezone.utc)).total_seconds();
                }
            }

            [ClassMethod]
            public static datetime strptime(CodeContext/*!*/ context, [NotNone] PythonType cls, [NotNone] string date_string, [NotNone] string format) {
                var module = context.LanguageContext.GetStrptimeModule();
                var _strptime_datetime = PythonOps.GetBoundAttr(context, module, "_strptime_datetime");
                return (datetime)PythonCalls.Call(context, _strptime_datetime, cls, date_string, format)!;
            }

            #region IRichComparable Members

            internal override int CompareTo(date other) {
                if (other is not datetime combo)
                    throw PythonOps.TypeError("can't compare datetime.datetime to {0}", PythonOps.GetPythonTypeName(other));

                if (CheckTzInfoBeforeCompare(this, combo)) {
                    int res = this.InternalDateTime.CompareTo(combo.InternalDateTime);

                    if (res != 0) return res;

                    return this._lostMicroseconds - combo._lostMicroseconds;
                } else {
                    TimeSpan delta = this.InternalDateTime - combo.InternalDateTime;
                    // hack
                    if (Math.Abs(delta.TotalHours) > 24 * 2) {
                        return delta > TimeSpan.Zero ? 1 : -1;
                    } else {
                        return this.UtcDateTime.CompareTo(combo.UtcDateTime);
                    }
                }
            }


            #endregion

            #region ICodeFormattable Members

            public override string/*!*/ __repr__(CodeContext/*!*/ context) {
                StringBuilder sb = new StringBuilder();
                // TODO: need to determine how to get the actual class name if a derived type (CP21478)
                sb.AppendFormat("datetime.datetime({0}, {1}, {2}, {3}, {4}",
                    InternalDateTime.Year,
                    InternalDateTime.Month,
                    InternalDateTime.Day,
                    InternalDateTime.Hour,
                    InternalDateTime.Minute);

                if (microsecond != 0) {
                    sb.AppendFormat(", {0}, {1}", second, microsecond);
                } else {
                    if (second != 0) {
                        sb.AppendFormat(", {0}", second);
                    }
                }

                if (_tz != null) {
                    sb.AppendFormat(", tzinfo={0}", PythonOps.Repr(context, _tz));
                }
                sb.Append(')');
                return sb.ToString();
            }
            #endregion

            private class UnifiedDateTime {
                public DateTime DateTime;
                public int LostMicroseconds;

                public override bool Equals(object? obj) {
                    return obj is UnifiedDateTime other && this.DateTime == other.DateTime && this.LostMicroseconds == other.LostMicroseconds;
                }

                public override int GetHashCode() {
                    return DateTime.GetHashCode() ^ LostMicroseconds;
                }

                public int CompareTo(UnifiedDateTime other) {
                    int res = this.DateTime.CompareTo(other.DateTime);

                    if (res != 0) return res;

                    return this.LostMicroseconds - other.LostMicroseconds;
                }
            }
        }

        [PythonType]
        public class time : ICodeFormattable {
            internal TimeSpan _timeSpan;
            internal int _lostMicroseconds;
            internal tzinfo? _tz;
            private UnifiedTime? _utcTime;

            // class attributes:
            public static readonly time max = new time(23, 59, 59, 999999, null);
            public static readonly time min = new time(0, 0, 0, 0, null);
            public static readonly timedelta resolution = timedelta.resolution;

            public time(int hour = 0,
                int minute = 0,
                int second = 0,
                int microsecond = 0,
                tzinfo? tzinfo = null) {

                PythonDateTime.ValidateInput(InputKind.Hour, hour);
                PythonDateTime.ValidateInput(InputKind.Minute, minute);
                PythonDateTime.ValidateInput(InputKind.Second, second);
                PythonDateTime.ValidateInput(InputKind.Microsecond, microsecond);

                // all inputs are positive
                this._timeSpan = new TimeSpan(0, hour, minute, second, microsecond / 1000);
                this._lostMicroseconds = microsecond % 1000;
                this._tz = tzinfo;
            }

            internal time(TimeSpan timeSpan, int lostMicroseconds, tzinfo? tzinfo) {
                this._timeSpan = timeSpan;
                this._lostMicroseconds = lostMicroseconds;
                this._tz = tzinfo;
            }

            // instance attributes:
            public int hour {
                get { return _timeSpan.Hours; }
            }

            public int minute {
                get { return _timeSpan.Minutes; }
            }

            public int second {
                get { return _timeSpan.Seconds; }
            }

            public int microsecond {
                get { return _timeSpan.Milliseconds * 1000 + _lostMicroseconds; }
            }

            public tzinfo? tzinfo {
                get { return _tz; }
            }

            private UnifiedTime UtcTime {
                get {
                    if (_utcTime == null) {
                        _utcTime = new UnifiedTime {
                            TimeSpan = _timeSpan,
                            LostMicroseconds = _lostMicroseconds
                        };

                        timedelta? delta = this.utcoffset();
                        if (delta != null) {
                            time utced = Add(this, -delta);
                            _utcTime.TimeSpan = utced._timeSpan;
                            _utcTime.LostMicroseconds = utced._lostMicroseconds;
                        }
                    }
                    return _utcTime;
                }
            }

            // supported operations
            private static time Add(time date, timedelta delta) {
                return new time(date._timeSpan.Add(delta.TimeSpanWithDaysAndSeconds), delta._microseconds + date._lostMicroseconds, date._tz);
            }

            public PythonTuple __reduce__() {
                return PythonTuple.MakeTuple(
                    DynamicHelpers.GetPythonType(this),
                    PythonTuple.MakeTuple(
                        this.hour,
                        this.minute,
                        this.second,
                        this.microsecond,
                        this.tzinfo
                    )
                );
            }

#if PYTHON_34 // removed in 3.5
            public bool __bool__() {
                return this.UtcTime.TimeSpan.Ticks != 0 || this.UtcTime.LostMicroseconds != 0;
            }

            public static explicit operator bool([NotNone] time time) {
                return time.__bool__();
            }
#endif

            // instance methods
            public object replace() {
                return this;
            }

            public object replace([ParamDictionary] IDictionary<object, object> dict) {
                int lhour = hour;
                int lminute = minute;
                int lsecond = second;
                int lmicrosecond = microsecond;
                tzinfo? tz = tzinfo;

                foreach (KeyValuePair<object, object> kvp in dict) {
                    if (kvp.Key is not string key) continue;

                    switch (key) {
                        case "hour":
                            lhour = CastToInt(kvp.Value);
                            break;
                        case "minute":
                            lminute = CastToInt(kvp.Value);
                            break;
                        case "second":
                            lsecond = CastToInt(kvp.Value);
                            break;
                        case "microsecond":
                            lmicrosecond = CastToInt(kvp.Value);
                            break;
                        case "tzinfo":
                            tz = kvp.Value as tzinfo;
                            break;
                    }
                }
                return new time(lhour, lminute, lsecond, lmicrosecond, tz);
            }

            public override string ToString() => isoformat();

            public string isoformat([NotNone] string timespec = "auto") {
                StringBuilder sb = new StringBuilder();
                PythonDateTime.FormatTime(sb, hour, minute, second, microsecond, timespec);

                timedelta? delta = utcoffset();
                if (delta != null) {
                    var ts = delta.TimeSpanWithDaysAndSeconds;
                    if (ts >= TimeSpan.Zero) {
                        sb.AppendFormat("+{0:d2}:{1:d2}", ts.Hours, ts.Minutes);
                    } else {
                        sb.AppendFormat("-{0:d2}:{1:d2}", -ts.Hours, -ts.Minutes);
                    }
                }

                return sb.ToString();
            }

            public string strftime(CodeContext/*!*/ context, [NotNone] string format) {
                return PythonTime.strftime(context,
                    format,
                    new DateTime(1900, 1, 1, _timeSpan.Hours, _timeSpan.Minutes, _timeSpan.Seconds, _timeSpan.Milliseconds),
                    _lostMicroseconds, _tz?.GetTimeZoneInfo(this));
            }

            public timedelta? utcoffset() {
                if (_tz == null) return null;
                timedelta? delta = _tz.utcoffset(null);
                PythonDateTime.ThrowIfInvalid(delta, "utcoffset");
                return delta;
            }

            public object? dst() {
                if (_tz == null) return null;
                timedelta? delta = _tz.dst(null);
                PythonDateTime.ThrowIfInvalid(delta, "dst");
                return delta;
            }

            public object? tzname() => _tz?.tzname(null);

            public override int GetHashCode() {
                return this.UtcTime.GetHashCode();
            }

            internal static bool CheckTzInfoBeforeCompare(time self, time other) {
                if (self._tz == other._tz) {
                    return true; // has the same TzInfo, Utcoffset will be skipped
                } else {
                    if ((self.utcoffset() is null) != (other.utcoffset() is null))
                        throw PythonOps.TypeError("can't compare offset-naive and offset-aware times");

                    return false;
                }
            }

            public override bool Equals(object? obj) {
                if (obj is not time other) return false;

                var self = this;

                if (_tz != other._tz) {
                    timedelta? offset1 = utcoffset();
                    timedelta? offset2 = other.utcoffset();
                    if (offset1 != offset2) {
                        if (offset1 is null || offset2 is null) return false; // mixed tz-aware & naive
                        self = Add(self, -offset1);
                        other = Add(other, -offset2);
                    }
                }

                return self._timeSpan == other._timeSpan && self._lostMicroseconds == other._lostMicroseconds;
            }

            #region Rich Comparison Members

            /// <summary>
            /// Helper function for doing the comparisons.
            /// </summary>
            private int CompareTo(time other) {
                if (CheckTzInfoBeforeCompare(this, other)) {
                    int res = this._timeSpan.CompareTo(other._timeSpan);
                    if (res != 0) return res;
                    return this._lostMicroseconds - other._lostMicroseconds;
                } else {
                    return this.UtcTime.CompareTo(other.UtcTime);
                }
            }

            public static bool operator >([NotNone] time self, [NotNone] time other) {
                return self.CompareTo(other) > 0;
            }

            public static bool operator <([NotNone] time self, [NotNone] time other) {
                return self.CompareTo(other) < 0;
            }

            public static bool operator >=([NotNone] time self, [NotNone] time other) {
                return self.CompareTo(other) >= 0;
            }

            public static bool operator <=([NotNone] time self, [NotNone] time other) {
                return self.CompareTo(other) <= 0;
            }

            #endregion

            #region ICodeFormattable Members

            public virtual string/*!*/ __repr__(CodeContext/*!*/ context) {
                StringBuilder sb = new StringBuilder();
                if (microsecond != 0)
                    sb.AppendFormat("datetime.time({0}, {1}, {2}, {3}", hour, minute, second, microsecond);
                else if (second != 0)
                    sb.AppendFormat("datetime.time({0}, {1}, {2}", hour, minute, second);
                else
                    sb.AppendFormat("datetime.time({0}, {1}", hour, minute);

                if (tzname() is string ltzname) {
                    // TODO: calling __repr__?
                    sb.AppendFormat(", tzinfo={0}", ltzname.ToLowerInvariant());
                }

                sb.Append(')');

                return sb.ToString();
            }

            #endregion

            public object? __format__(CodeContext/*!*/ context, [NotNone] string dateFormat) {
                if (string.IsNullOrEmpty(dateFormat)) {
                    return PythonOps.ToString(context, this);
                } else {
                    // If we're a subtype, there might be a strftime overload,
                    // so call it if it exists.
                    if (GetType() == typeof(time)) {
                        return strftime(context, dateFormat);
                    } else {
                        return PythonOps.Invoke(context, this, "strftime", dateFormat);
                    }
                }
            }

            // overload to make test_datetime happy
            public object? __format__(CodeContext/*!*/ context, [NotNone] object spec) {
                if (spec is string s) return __format__(context, s);
                if (spec is Extensible<string> es) return __format__(context, es.Value);
                throw PythonOps.TypeError("__format__() argument 1 must be str, not {0}", PythonOps.GetPythonTypeName(spec));
            }

            private class UnifiedTime {
                public TimeSpan TimeSpan;
                public int LostMicroseconds;

                public override bool Equals(object? obj) {
                    return obj is UnifiedTime other && this.TimeSpan == other.TimeSpan && this.LostMicroseconds == other.LostMicroseconds;
                }

                public override int GetHashCode() {
                    return TimeSpan.GetHashCode() ^ LostMicroseconds;
                }

                public int CompareTo(UnifiedTime other) {
                    int res = this.TimeSpan.CompareTo(other.TimeSpan);
                    if (res != 0) return res;
                    return this.LostMicroseconds - other.LostMicroseconds;
                }
            }
        }

        [PythonType]
        public class tzinfo {
            public tzinfo() {
            }

            public tzinfo([NotNone] params object?[] args) {
            }

            public tzinfo([ParamDictionary] PythonDictionary dict, [NotNone] params object?[] args) {
            }

            public virtual object fromutc([NotNone] datetime dt) {
                if (dt is null) throw PythonOps.TypeError($"{nameof(fromutc)}: argument must be a datetime");
                if (!ReferenceEquals(this, dt.tzinfo)) throw PythonOps.ValueError($"{nameof(fromutc)}: dt.tzinfo is not self");

                timedelta? dtOffset = utcoffset(dt) ?? throw PythonOps.ValueError($"{nameof(fromutc)}: non-None utcoffset() result required");
                timedelta? dtDst = dst(dt) ?? throw PythonOps.ValueError($"{nameof(fromutc)}: non-None dst() result required");

                timedelta delta = dtOffset - dtDst;
                dt += delta; // convert to standard LOCAL time
                dtDst = dt.dst();
                if (dtDst is null) throw PythonOps.ValueError($"{nameof(fromutc)}: tz.dst() gave inconsistent results; cannot convert");

                return dt + dtDst;
            }

            public virtual timedelta? dst(object? dt) {
                throw new NotImplementedException($"a tzinfo subclass must implement {nameof(dst)}()");
            }

            public virtual string tzname(object? dt) {
                throw new NotImplementedException($"a tzinfo subclass must implement {nameof(tzname)}()");
            }

            public virtual timedelta? utcoffset(object? dt) {
                throw new NotImplementedException($"a tzinfo subclass must implement {nameof(utcoffset)}()");
            }

            public PythonTuple __reduce__(CodeContext/*!*/ context) {
                object? args = PythonTuple.EMPTY;
                if (PythonOps.TryGetBoundAttr(context, this, "__getinitargs__", out var getinitargs)) {
                    args = PythonCalls.Call(context, getinitargs);
                }

                if (GetType() == typeof(tzinfo) ||
                    !PythonOps.TryGetBoundAttr(context, this, "__dict__", out object? dict)) {
                    return PythonTuple.MakeTuple(DynamicHelpers.GetPythonType(this), args);
                }

                return PythonTuple.MakeTuple(DynamicHelpers.GetPythonType(this), args, dict);
            }

            internal TimeZoneInfo GetTimeZoneInfo(time dt) {
                var name = tzname(dt);
                // TODO: what happens if utcoffset is null...
                return TimeZoneInfo.CreateCustomTimeZone(name, utcoffset(dt)?.TimeSpanWithDaysAndSeconds ?? default, name, name);
            }
            internal TimeZoneInfo GetTimeZoneInfo(datetime dt) {
                var name = tzname(dt);
                // TODO: what happens if utcoffset is null...
                return TimeZoneInfo.CreateCustomTimeZone(name, utcoffset(dt)?.TimeSpanWithDaysAndSeconds ?? default, name, name);
            }
        }

        [PythonType]
        public sealed class timezone : tzinfo, ICodeFormattable, IEquatable<timezone> {
            private readonly timedelta _offset;
            private readonly string? _name;

            private timezone(timedelta offset, string? name = null) {
                if (offset <= -timedelta._DayResolution || offset >= timedelta._DayResolution)
                    throw PythonOps.ValueError($"offset must be a timedelta strictly between -timedelta(hours=24) and timedelta(hours=24), not {PythonOps.Repr(DefaultContext.Default, offset)}.");
                _offset = offset;
                _name = name;
            }

            public static timezone __new__(CodeContext context, [NotNone] PythonType cls, [NotNone] timedelta offset)
                => __new__(context, cls, offset, null!);

            public static timezone __new__(CodeContext context, [NotNone] PythonType cls, [NotNone] timedelta offset, [NotNone] string name) {
                if (name is null && offset.Equals(timedelta.Zero))
                    return utc;
                return new timezone(offset, name);
            }

            public static timezone utc { get; } = new timezone(timedelta.Zero);

            public static timezone min { get; } = new timezone(new timedelta(-1, 60, 0));

            public static timezone max { get; } = new timezone(new timedelta(0, 86340, 0));

            public override timedelta? utcoffset(object? dt) {
                if (dt is not null && dt is not datetime) throw PythonOps.TypeError("utcoffset(dt) argument must be a datetime instance or None, not {0}", PythonOps.GetPythonTypeName(dt));
                return _offset;
            }

            public override timedelta? dst(object? dt) {
                if (dt is not null && dt is not datetime) throw PythonOps.TypeError("dst(dt) argument must be a datetime instance or None, not {0}", PythonOps.GetPythonTypeName(dt));
                return null;
            }

            public override object fromutc([NotNone] datetime dt) {
                if (!ReferenceEquals(this, dt.tzinfo)) throw PythonOps.ValueError($"{nameof(fromutc)}: dt.tzinfo is not self");
                return dt + _offset;
            }

            private bool IsUtc => ReferenceEquals(this, utc);

            public override string tzname(object? dt) {
                if (dt is not null && dt is not datetime) throw PythonOps.TypeError("tzname(dt) argument must be a datetime instance or None, not {0}", PythonOps.GetPythonTypeName(dt));
                if (_name is not null) return _name;

                if (IsUtc) return "UTC";

                var totalSeconds = _offset.total_seconds();
                var time = TimeSpan.FromSeconds(totalSeconds).ToString("c");
                if (totalSeconds >= 0) time = "+" + time; // prefix with 0
                if (time.EndsWith(":00", StringComparison.OrdinalIgnoreCase)) time = time.Substring(0, time.Length - 3); // remove trailing seconds
                return $"UTC" + time;
            }

            public string __str__() => tzname(null);

            #region ICodeFormattable Members

            public string __repr__(CodeContext context) {
                if (IsUtc)
                    return "datetime.timezone.utc";
                if (_name is null)
                    return $"datetime.timezone({PythonOps.Repr(context, _offset)})";
                return $"datetime.timezone({PythonOps.Repr(context, _offset)}, {PythonOps.Repr(context, _name)})";
            }

            #endregion

            public PythonTuple __getinitargs__(CodeContext context) {
                if (_name is null) return PythonTuple.MakeTuple(_offset);
                return PythonTuple.MakeTuple(_offset, _name);
            }

#pragma warning disable CS8767 // Nullability of reference types in type of parameter doesn't match implicitly implemented member (possibly because of nullability attributes).
            public bool Equals([NotNone] timezone other)
                => _offset.Equals(other._offset);
#pragma warning restore CS8767 // Nullability of reference types in type of parameter doesn't match implicitly implemented member (possibly because of nullability attributes).

            public override bool Equals(object? obj)
                => obj is timezone other && Equals(other);

            public override int GetHashCode()
                => _offset.GetHashCode();

            internal static timezone GetTimezone(DateTime time, TimeZoneInfo tzinfo)
                => new timezone(new timedelta(tzinfo.GetUtcOffset(time), 0), tzinfo.IsDaylightSavingTime(time) ? tzinfo.DaylightName : tzinfo.StandardName);
        }
    }
}
